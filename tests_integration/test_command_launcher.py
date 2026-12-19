"""Tests of the central command launcher select entity (T720, D-051)."""

from typing import Any

import pytest
from homeassistant.config_entries import ConfigEntryState
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import ServiceValidationError
from homeassistant.helpers import entity_registry as er

from custom_components.qoffeeautomat.const import COMMAND_LAUNCHER_KEY, DOMAIN
from custom_components.qoffeeautomat.protocol import (
    CommandDescriptor,
    ControlDescriptor,
    VariableDescriptor,
)
from custom_components.qoffeeautomat.select import (
    QoffeeAutomatCommandLauncherSelect,
    build_command_launcher_options,
)
from tests_integration.fake_agent import FakeAgent
from tests_integration.helpers import (
    NEW_REV,
    SECOND_REV,
    EntryFactory,
    attribute_of,
    changed_manifest,
    entity_id_of,
    find_entity_id,
    state_of,
)

NO_CONTROL_CMD: dict[str, Any] = {
    "id": "open_browser",
    "name": "Open browser",
    "control": {"type": "none"},
}
ABSENT_CONTROL_CMD: dict[str, Any] = {
    "id": "backup_files",
    "name": "Backup files",
}
DEFAULTED_VAR_CMD: dict[str, Any] = {
    "id": "greet_default",
    "name": "Greet",
    "vars": [
        {"name": "Who", "type": "string", "required": True, "default": "World"},
    ],
    "control": {"type": "none"},
}
OPTIONAL_VAR_CMD: dict[str, Any] = {
    "id": "cleanup_tmp",
    "name": "Cleanup temp",
    "vars": [
        {"name": "DryRun", "type": "bool", "required": False},
    ],
    "control": {"type": "none"},
}
# Commands that must be excluded from the launcher.
SYSTEM_CMD: dict[str, Any] = {
    "id": "agent_restart",
    "name": "Restart agent",
    "control": {"type": "button"},
}
SWITCH_CMD: dict[str, Any] = {
    "id": "set_mute",
    "name": "Mute",
    "vars": [{"name": "Muted", "type": "bool", "required": True}],
    "control": {"type": "switch", "var": "Muted"},
}
REQUIRED_VAR_CMD: dict[str, Any] = {
    "id": "needs_value",
    "name": "Needs value",
    "vars": [{"name": "Value", "type": "string", "required": True}],
    "control": {"type": "none"},
}
# Duplicate display names.
DUP_ONE_CMD: dict[str, Any] = {
    "id": "restart_audio_a",
    "name": "Restart audio",
    "control": {"type": "none"},
}
DUP_TWO_CMD: dict[str, Any] = {
    "id": "restart_audio_b",
    "name": "Restart audio",
    "control": {"type": "button"},
}


def launcher_id(hass: HomeAssistant, agent: FakeAgent) -> str:
    """Return the entity id of the central command launcher select."""
    return entity_id_of(hass, "select", agent.agent_id, COMMAND_LAUNCHER_KEY)


def find_launcher(hass: HomeAssistant, agent: FakeAgent) -> str | None:
    """Return the entity id of the launcher if registered."""
    return find_entity_id(hass, "select", agent.agent_id, COMMAND_LAUNCHER_KEY)


async def select_option(hass: HomeAssistant, entity_id: str, option: str) -> None:
    """Call ``select.select_option`` and wait for completion."""
    await hass.services.async_call(
        "select",
        "select_option",
        {"entity_id": entity_id, "option": option},
        blocking=True,
    )


def test_build_command_launcher_options_filters_and_disambiguates() -> None:
    """Only eligible commands appear; duplicate and colliding names get IDs."""
    commands = [
        CommandDescriptor(
            "agent_update", "Update agent", control=ControlDescriptor("button")
        ),
        CommandDescriptor(
            "sw",
            "Mute",
            vars=(VariableDescriptor("M", "bool", True),),
            control=ControlDescriptor("switch", "M"),
        ),
        CommandDescriptor(
            "sel",
            "Profile",
            vars=(VariableDescriptor("P", "enum", True, options=("a",)),),
            control=ControlDescriptor("select", "P"),
        ),
        CommandDescriptor(
            "num",
            "Volume",
            vars=(VariableDescriptor("V", "int", True),),
            control=ControlDescriptor("number", "V"),
        ),
        CommandDescriptor(
            "txt",
            "Say",
            vars=(VariableDescriptor("T", "string", True),),
            control=ControlDescriptor("text", "T"),
        ),
        CommandDescriptor(
            "req",
            "Needs input",
            vars=(VariableDescriptor("X", "string", True),),
            control=ControlDescriptor("none"),
        ),
        CommandDescriptor("foo", "Alpha", control=None),
        CommandDescriptor("bar", "Alpha", control=ControlDescriptor("none")),
        CommandDescriptor("baz", "Alpha (foo)", control=ControlDescriptor("button")),
        CommandDescriptor(
            "opt",
            "Optional",
            vars=(VariableDescriptor("D", "string", required=True, default="ok"),),
            control=ControlDescriptor("none"),
        ),
    ]

    result = build_command_launcher_options(commands)

    assert result == {
        "Alpha (bar)": "bar",
        "Alpha (foo)": "foo",
        "Alpha (foo) (baz)": "baz",
        "Optional": "opt",
    }


async def test_launcher_lists_eligible_commands_and_filters_others(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Eligible commands appear sorted; others are filtered out."""
    fake_agent.set_manifest(
        changed_manifest(
            fake_agent,
            add_commands=[
                NO_CONTROL_CMD,
                ABSENT_CONTROL_CMD,
                DEFAULTED_VAR_CMD,
                OPTIONAL_VAR_CMD,
                SYSTEM_CMD,
                SWITCH_CMD,
                REQUIRED_VAR_CMD,
                DUP_ONE_CMD,
                DUP_TWO_CMD,
            ],
        )
    )
    await entry_factory()

    entity_id = launcher_id(hass, fake_agent)
    options = attribute_of(hass, entity_id, "options")
    # Default fixture includes lock_session (button, no required vars).
    # It excludes set_display_profile (select), set_volume (number), say_text (text).
    assert options == [
        "Backup files",
        "Cleanup temp",
        "Greet",
        "Lock session",
        "Open browser",
        "Restart audio (restart_audio_a)",
        "Restart audio (restart_audio_b)",
    ]
    assert state_of(hass, entity_id) == "unknown"

    registry = er.async_get(hass)
    entry = registry.async_get(entity_id)
    assert entry is not None
    assert entry.unique_id == f"{fake_agent.agent_id}_{COMMAND_LAUNCHER_KEY}"
    assert entry.translation_key == "command_launcher"

    # Dedicated opt-in button entities continue to exist alongside the launcher.
    assert (
        find_entity_id(hass, "button", fake_agent.agent_id, "lock_session") is not None
    )
    assert (
        find_entity_id(hass, "button", fake_agent.agent_id, "restart_audio_b")
        is not None
    )
    # Commands with control "none" do not create individual button entities.
    assert find_entity_id(hass, "button", fake_agent.agent_id, "open_browser") is None


async def test_selecting_option_runs_command_and_resets_current_option(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Selecting an option runs the command with ``wait=False`` and resets state."""
    fake_agent.set_manifest(
        changed_manifest(
            fake_agent,
            add_commands=[NO_CONTROL_CMD, DUP_ONE_CMD, DUP_TWO_CMD],
        )
    )
    await entry_factory()

    entity_id = launcher_id(hass, fake_agent)

    # Run the same command twice in a row without switching options.
    await select_option(hass, entity_id, "Open browser")
    assert fake_agent.runs[-1]["command"] == "open_browser"
    assert "vars" not in fake_agent.runs[-1]
    assert fake_agent.runs[-1]["wait"] is False
    assert state_of(hass, entity_id) == "unknown"

    await select_option(hass, entity_id, "Open browser")
    assert len(fake_agent.runs) == 2
    assert fake_agent.runs[-1]["command"] == "open_browser"
    assert state_of(hass, entity_id) == "unknown"

    # Disambiguated duplicate name maps to the exact command id.
    await select_option(hass, entity_id, "Restart audio (restart_audio_b)")
    assert fake_agent.runs[-1]["command"] == "restart_audio_b"
    assert state_of(hass, entity_id) == "unknown"


async def test_launcher_updates_dynamically_and_removes_when_empty(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Adding/removing commands updates options and removes/recreates the entity."""
    entry = await entry_factory()
    entity_id = launcher_id(hass, fake_agent)
    assert attribute_of(hass, entity_id, "options") == ["Lock session"]

    # Add a new command dynamically without reload.
    fake_agent.set_manifest(
        changed_manifest(fake_agent, rev=NEW_REV, add_commands=[NO_CONTROL_CMD])
    )
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(
        lambda: (
            attribute_of(hass, entity_id, "options") == ["Lock session", "Open browser"]
        )
    )
    assert entry.state is ConfigEntryState.LOADED

    # Remove all eligible commands: launcher entity and registry entry are removed.
    fake_agent.set_manifest(
        changed_manifest(
            fake_agent,
            rev=SECOND_REV,
            remove_commands=["lock_session", "open_browser"],
        )
    )
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(lambda: find_launcher(hass, fake_agent) is None)
    await hass.async_block_till_done()
    assert hass.states.get(entity_id) is None

    # Add an eligible command back: launcher entity is recreated cleanly.
    fake_agent.set_manifest(
        changed_manifest(
            fake_agent, rev="cccccccccccc", add_commands=[ABSENT_CONTROL_CMD]
        )
    )
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(lambda: find_launcher(hass, fake_agent) is not None)
    recreated = launcher_id(hass, fake_agent)
    assert attribute_of(hass, recreated, "options") == ["Backup files"]


async def test_launcher_not_created_when_no_eligible_commands_exist(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """With only stateful/system/required-var commands, no launcher entity exists."""
    fake_agent.set_manifest(
        changed_manifest(
            fake_agent,
            remove_commands=["lock_session"],
            add_commands=[SYSTEM_CMD, SWITCH_CMD, REQUIRED_VAR_CMD],
        )
    )
    await entry_factory()

    assert find_launcher(hass, fake_agent) is None
    registry = er.async_get(hass)
    assert (
        registry.async_get_entity_id(
            "select", DOMAIN, f"{fake_agent.agent_id}_{COMMAND_LAUNCHER_KEY}"
        )
        is None
    )


async def test_launcher_rejects_unknown_option_when_called_directly(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Calling ``async_select_option`` with an unknown label raises validation error."""
    entry = await entry_factory()
    runtime = entry.runtime_data
    entity = QoffeeAutomatCommandLauncherSelect(
        runtime, {"Open browser": "open_browser"}
    )
    assert entity.current_option is None

    with pytest.raises(ServiceValidationError) as error:
        await entity.async_select_option("Does not exist")
    assert error.value.translation_domain == DOMAIN
    assert error.value.translation_key == "command_rejected"
