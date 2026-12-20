"""The managed apps of an agent, read from its manifest (PLAN.md S06, S10, T725).

The agent announces every enabled app as the command ``app_<id>`` with the state metric
``app.<id>.running``. This module recognises them and builds what the launcher select
and the running-apps sensor show. It needs nothing of Home Assistant, so the manifest
manager can use it too.
"""

from collections import Counter
from collections.abc import Iterable
from dataclasses import dataclass

from .const import (
    APP_COMMAND_PREFIX,
    APP_METRIC_PREFIX,
    APP_METRIC_SUFFIX,
    APPS_DEVICE_SUFFIX,
    DOMAIN,
)
from .protocol import CommandDescriptor


@dataclass(frozen=True, slots=True)
class ManagedApp:
    """One managed app of the manifest."""

    id: str
    name: str

    @property
    def command_id(self) -> str:
        """Id of the command that starts and stops the app."""
        return f"{APP_COMMAND_PREFIX}{self.id}"

    @property
    def metric_id(self) -> str:
        """Id of the metric that tells whether the app is running."""
        return metric_id_of(self.id)


def metric_id_of(app_id: str) -> str:
    """Return the id of the running metric of an app."""
    return f"{APP_METRIC_PREFIX}{app_id}{APP_METRIC_SUFFIX}"


def is_app_metric(metric_id: str) -> bool:
    """Return whether ``metric_id`` is the running metric of a managed app."""
    return (
        len(metric_id) > len(APP_METRIC_PREFIX) + len(APP_METRIC_SUFFIX)
        and metric_id.startswith(APP_METRIC_PREFIX)
        and metric_id.endswith(APP_METRIC_SUFFIX)
    )


def app_of_command(command: CommandDescriptor) -> ManagedApp | None:
    """Return the managed app behind a command, or ``None`` for any other command.

    Only a command whose id is ``app_<id>`` and whose control names the metric
    ``app.<id>.running`` counts; a user command that happens to start with ``app_`` does
    not.
    """
    if not command.id.startswith(APP_COMMAND_PREFIX):
        return None
    app_id = command.id[len(APP_COMMAND_PREFIX) :]
    if not app_id:
        return None
    control = command.control
    if control is None or control.state_metric != metric_id_of(app_id):
        return None
    return ManagedApp(app_id, command.name)


def managed_apps(commands: Iterable[CommandDescriptor]) -> list[ManagedApp]:
    """Return the managed apps among ``commands``, sorted by name and id."""
    apps = (app for command in commands if (app := app_of_command(command)))
    return sorted(apps, key=lambda app: (app.name.casefold(), app.name, app.id))


def build_app_launcher_options(apps: Iterable[ManagedApp]) -> dict[str, str]:
    """Build ``option label -> app id`` for the app launcher.

    The labels are the names of the apps, sorted without regard to case. A name that
    several apps share is disambiguated with ``" (<id>)"``.
    """
    items = list(apps)
    name_counts = Counter(app.name for app in items)
    candidates: list[tuple[str, str]] = []
    used_labels: set[str] = set()
    for app in sorted(items, key=lambda item: (item.name.casefold(), item.id)):
        label = f"{app.name} ({app.id})" if name_counts[app.name] > 1 else app.name
        if label in used_labels:
            label = f"{app.name} ({app.id})"
        used_labels.add(label)
        candidates.append((label, app.id))
    return dict(sorted(candidates, key=lambda item: (item[0].casefold(), item[1])))


def resolve_app(apps: Iterable[ManagedApp], reference: str) -> ManagedApp | None:
    """Find an app by its id or by the id of its command (``app_<id>``).

    An exact app id wins, so an app whose id itself begins with ``app_`` is still found.
    """
    wanted = reference.strip()
    by_id = {app.id: app for app in apps}
    if wanted in by_id:
        return by_id[wanted]
    if wanted.startswith(APP_COMMAND_PREFIX):
        return by_id.get(wanted[len(APP_COMMAND_PREFIX) :])
    return None


def apps_device_identifier(agent_id: str) -> tuple[str, str]:
    """Return the device identifier of the sub-device that holds the app switches."""
    return (DOMAIN, f"{agent_id}{APPS_DEVICE_SUFFIX}")
