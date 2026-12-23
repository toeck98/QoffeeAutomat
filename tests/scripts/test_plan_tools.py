"""Tests for scripts/plan/validate.py and scripts/plan/next_task.py (task T005).

Most tests call ``main()`` of the scripts in the test process, which is much faster
than starting an interpreter per case. One smoke test per script still runs it as a
program, so the command line and the exit status stay covered.
"""

import copy
import functools
import importlib.util
import subprocess
import sys
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path
from types import ModuleType
from typing import Any

import pytest
import yaml

ROOT = Path(__file__).resolve().parents[2]
VALIDATE = ROOT / "scripts" / "plan" / "validate.py"
NEXT_TASK = ROOT / "scripts" / "plan" / "next_task.py"
PLAN_DIR = ROOT / "docs" / "plan"
LABELS = ROOT / ".github" / "labels.yml"

# The safe loader and dumper of libyaml when PyYAML has it, like the scripts.
SAFE_LOADER = getattr(yaml, "CSafeLoader", yaml.SafeLoader)
SAFE_DUMPER = getattr(yaml, "CSafeDumper", yaml.SafeDumper)


def load_script(name: str, path: Path) -> ModuleType:
    """Import a script of scripts/plan as a module."""
    spec = importlib.util.spec_from_file_location(name, path)
    assert spec is not None
    assert spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


PLAN_VALIDATE = load_script("plan_validate", VALIDATE)
PLAN_NEXT_TASK = load_script("plan_next_task", NEXT_TASK)


@dataclass(frozen=True, slots=True)
class Outcome:
    """Exit status and output of a script, run in the process or as a program."""

    returncode: int
    stdout: str
    stderr: str


def run(script: Path, *args: str) -> subprocess.CompletedProcess[str]:
    """Run a script with the current interpreter and capture its output."""
    return subprocess.run(
        [sys.executable, str(script), *args],
        capture_output=True,
        text=True,
        check=False,
    )


def call(
    main: Callable[[list[str] | None], int],
    capsys: pytest.CaptureFixture[str],
    *args: str,
) -> Outcome:
    """Call ``main()`` of a script in the test process and capture its output."""
    capsys.readouterr()
    # Always pass a list: with None, argparse would parse the arguments of pytest.
    returncode = main(list(args))
    captured = capsys.readouterr()
    return Outcome(returncode, captured.out, captured.err)


def load_yaml(text: str) -> Any:
    # SAFE_LOADER is CSafeLoader or SafeLoader, which ruff cannot see through.
    return yaml.load(text, Loader=SAFE_LOADER)  # noqa: S506


def dump_yaml(data: Any) -> str:
    options: dict[str, Any] = {"sort_keys": False, "allow_unicode": True}
    text: str = yaml.dump(data, Dumper=SAFE_DUMPER, **options)
    return text


@functools.cache
def _committed_tasks() -> dict[str, Any]:
    """Parse the committed tasks.yaml once per test session."""
    data: dict[str, Any] = load_yaml(
        (PLAN_DIR / "tasks.yaml").read_text(encoding="utf-8")
    )
    return data


def load_tasks() -> dict[str, Any]:
    """Return a copy of the committed tasks.yaml that a test may change."""
    return copy.deepcopy(_committed_tasks())


def find(data: dict[str, Any], task_id: str) -> dict[str, Any]:
    for task in data["tasks"]:
        if task["id"] == task_id:
            found: dict[str, Any] = task
            return found
    raise AssertionError(f"task {task_id} not found")


def write_plan(tmp_path: Path, mutate: Callable[[dict[str, Any]], None]) -> Path:
    """Copy PLAN.md and a modified copy of tasks.yaml into tmp_path/plan."""
    plan_dir = tmp_path / "plan"
    plan_dir.mkdir()
    (plan_dir / "PLAN.md").write_bytes((PLAN_DIR / "PLAN.md").read_bytes())
    data = load_tasks()
    mutate(data)
    (plan_dir / "tasks.yaml").write_text(dump_yaml(data), encoding="utf-8")
    return plan_dir


def validate(
    capsys: pytest.CaptureFixture[str], plan_dir: Path, labels: Path = LABELS
) -> Outcome:
    """Validate the plan in plan_dir together with a label file (the real one)."""
    return call(
        PLAN_VALIDATE.main,
        capsys,
        "--plan-dir",
        str(plan_dir),
        "--labels-file",
        str(labels),
    )


def next_task(capsys: pytest.CaptureFixture[str], *args: str) -> Outcome:
    """Run next_task.py in the test process."""
    return call(PLAN_NEXT_TASK.main, capsys, *args)


# -- validate.py ----------------------------------------------------------------


def test_committed_plan_is_valid() -> None:
    """Smoke test of the command line: the committed plan passes (exit status 0)."""
    result = run(VALIDATE)
    assert result.returncode == 0, result.stderr
    assert result.stdout.startswith("OK:")


@pytest.mark.parametrize(
    ("task_id", "field", "value", "expected"),
    [
        ("T002", "depends_on", ["T00l"], "unknown task 'T00l'"),
        ("T002", "depends_on", ["T002"], "depends on itself"),
        ("T002", "status", "finished", "invalid status"),
        ("T002", "spec", ["S99"], "unknown spec section 'S99'"),
        ("T002", "requirements", ["R-99"], "unknown requirement 'R-99'"),
        ("T002", "area", ["bogus"], "unknown area 'bogus'"),
        ("T002", "milestone", "M7", "does not match M7"),
        ("T002", "milestone", "M42", "unknown milestone M42"),
        ("T002", "size", "XL", "invalid size"),
        ("T002", "actor", "robot", "invalid actor"),
        ("T002", "platform", "beos", "invalid platform"),
        ("T002", "acceptance", [], "'acceptance' must not be empty"),
        ("T002", "status", "blocked", "needs a 'blocked_reason'"),
        ("T002", "blocked_reason", "waiting", "only allowed when blocked"),
        ("T002", "colour", "red", "unknown field 'colour'"),
    ],
)
def test_validate_reports_a_broken_plan(
    tmp_path: Path,
    capsys: pytest.CaptureFixture[str],
    task_id: str,
    field: str,
    value: Any,
    expected: str,
) -> None:
    def mutate(data: dict[str, Any]) -> None:
        find(data, task_id)[field] = value

    result = validate(capsys, write_plan(tmp_path, mutate))
    assert result.returncode == 1
    assert expected in result.stderr


def test_validate_reports_done_depending_on_todo(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    def mutate(data: dict[str, Any]) -> None:
        find(data, "T002")["status"] = "todo"

    result = validate(capsys, write_plan(tmp_path, mutate))
    assert result.returncode == 1
    assert "is done but T002 is todo" in result.stderr


def test_validate_reports_a_dependency_cycle(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    def mutate(data: dict[str, Any]) -> None:
        find(data, "T002")["depends_on"] = ["T003"]
        find(data, "T003")["depends_on"] = ["T002"]

    result = validate(capsys, write_plan(tmp_path, mutate))
    assert result.returncode == 1
    assert "dependency cycle" in result.stderr


def test_validate_reports_a_duplicate_id(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    def mutate(data: dict[str, Any]) -> None:
        find(data, "T003")["id"] = "T002"

    result = validate(capsys, write_plan(tmp_path, mutate))
    assert result.returncode == 1
    assert "duplicate task id T002" in result.stderr


def test_validate_reports_a_missing_top_level_key(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    def mutate(data: dict[str, Any]) -> None:
        del data["milestones"]

    result = validate(capsys, write_plan(tmp_path, mutate))
    assert result.returncode == 1
    assert "missing top-level key 'milestones'" in result.stderr


def test_validate_requires_a_label_for_every_area(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    labels = tmp_path / "labels.yml"
    labels.write_text('- name: "area:repo"\n  color: "1d76db"\n', encoding="utf-8")
    plan_dir = write_plan(tmp_path, lambda data: None)
    result = validate(capsys, plan_dir, labels)
    assert result.returncode == 1
    assert "has no label 'area:ci'" in result.stderr


def test_validate_fails_for_a_missing_plan(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    result = call(PLAN_VALIDATE.main, capsys, "--plan-dir", str(tmp_path))
    assert result.returncode == 2
    assert "cannot read the plan" in result.stderr


# -- next_task.py ---------------------------------------------------------------


def test_next_task_returns_a_dependency_free_task_when_only_t001_is_done(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    data = load_tasks()
    for task in data["tasks"]:
        task["status"] = "done" if task["id"] == "T001" else "todo"
    tasks_file = tmp_path / "tasks.yaml"
    tasks_file.write_text(dump_yaml(data), encoding="utf-8")

    first = next_task(capsys, "--tasks-file", str(tasks_file))
    assert first.returncode == 0
    assert load_yaml(first.stdout)["id"] == "T002"

    listing = next_task(capsys, "--all", "--ids", "--tasks-file", str(tasks_file))
    ids = listing.stdout.split()
    assert ids[0] == "T002"
    assert {"T003", "T004", "T005"} <= set(ids)
    for task_id in ids:
        assert set(find(data, task_id)["depends_on"]) <= {"T001"}


def test_next_task_skips_human_tasks_and_unfinished_dependencies(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    def task(task_id: str, actor: str, status: str, deps: list[str]) -> dict[str, Any]:
        return {"id": task_id, "actor": actor, "status": status, "depends_on": deps}

    tasks = [
        task("T001", "agent", "done", []),
        task("T002", "human", "todo", []),
        task("T003", "agent", "todo", ["T002"]),
        task("T004", "agent+human", "todo", ["T001"]),
        task("T005", "agent", "in_progress", []),
    ]
    tasks_file = tmp_path / "tasks.yaml"
    tasks_file.write_text(dump_yaml({"tasks": tasks}), encoding="utf-8")

    result = next_task(capsys, "--all", "--ids", "--tasks-file", str(tasks_file))
    assert result.stdout.split() == ["T004"]


def test_next_task_exits_with_one_when_nothing_is_eligible(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    done = {"id": "T001", "actor": "agent", "status": "done", "depends_on": []}
    tasks_file = tmp_path / "tasks.yaml"
    tasks_file.write_text(dump_yaml({"tasks": [done]}), encoding="utf-8")

    assert next_task(capsys, "--tasks-file", str(tasks_file)).returncode == 1
    assert next_task(capsys, "--all", "--tasks-file", str(tasks_file)).returncode == 0


def test_next_task_runs_on_the_committed_plan() -> None:
    """Smoke test of the command line: --all on the committed plan (exit status 0)."""
    result = run(NEXT_TASK, "--all")
    assert result.returncode == 0, result.stderr
