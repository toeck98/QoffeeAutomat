"""Tests of the managed apps in Home Assistant (T725).

Every enabled app of the agent is announced as the command ``app_<id>`` with the state
metric ``app.<id>.running``. An app without a dedicated switch has the control ``none``:
it creates no switch and no binary sensor, but it is listed in the central app launcher
and the running-apps sensor, and the actions ``start_app``, ``stop_app`` and
``toggle_app`` control it. The option ``apps_sub_device`` puts the dedicated switches on
a device of their own.
"""

import asyncio
from typing import Any, NamedTuple

import pytest
from homeassistant.config_entries import ConfigEntryState
from homeassistant.core import HomeAssistant
from homeassistant.data_entry_flow import FlowResultType
from homeassistant.exceptions import ServiceValidationError
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers import entity_registry as er
from pytest_homeassistant_custom_component.common import MockConfigEntry

from custom_components.qoffeeautomat.const import (
    APP_LAUNCHER_KEY,
    COMMAND_LAUNCHER_KEY,
    CONF_APPS_SUB_DEVICE,
    CONF_BROADCAST,
    DEFAULT_BROADCAST,
    DOMAIN,
    RUNNING_APPS_KEY,
)
from custom_components.qoffeeautomat.managed_apps import (
    ManagedApp,
    app_of_command,
    build_app_launcher_options,
    is_app_metric,
    managed_apps,
    resolve_app,
)
from custom_components.qoffeeautomat.protocol import (
    CommandDescriptor,
    ControlDescriptor,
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

THIRD_REV = "cccccccccccc"
FOURTH_REV = "dddddddddddd"

SWITCH_CMD: dict[str, Any] = {
    "id": "set_mute",
    "name": "Mute",
    "vars": [{"name": "Muted", "type": "bool", "required": True}],
    "control": {"type": "switch", "var": "Muted"},
}
NO_CONTROL_CMD: dict[str, Any] = {
    "id": "open_browser",
    "name": "Open browser",
    "control": {"type": "none"},
}
# A user command that happens to look like an app command but names no running metric.
LOOKALIKE_CMD: dict[str, Any] = {
    "id": "app_lookalike",
    "name": "Lookalike",
    "control": {"type": "none"},
}


class AppSpec(NamedTuple):
    """An app of the agent: id, name, and whether it has a switch of its own."""

    id: str
    name: str
    switch: bool = False


SPOTIFY = AppSpec("spotify", "Spotify")
OBS = AppSpec("obs", "OBS Studio")


def app_command(app: AppSpec) -> dict[str, Any]:
    """Return the command of an app the way the agent announces it."""
    control: dict[str, Any] = {
        "type": "switch" if app.switch else "none",
        "state_metric": f"app.{app.id}.running",
    }
    if app.switch:
        control["var"] = "Running"
    return {
        "id": f"app_{app.id}",
        "name": app.name,
        "vars": [{"name": "Running", "type": "bool", "required": True}],
        "control": control,
    }


def app_metric(app: AppSpec) -> dict[str, Any]:
    """Return the running metric of an app the way the agent announces it."""
    return {
        "id": f"app.{app.id}.running",
        "name": app.name,
        "kind": "binary_sensor",
        "value_type": "bool",
        "device_class": "running",
        "enabled_default": True,
    }


def apps_manifest(
    fake_agent: FakeAgent,
    add: list[AppSpec] | None = None,
    remove: list[AppSpec] | None = None,
    *,
    rev: str = NEW_REV,
    extra_commands: list[dict[str, Any]] | None = None,
) -> dict[str, Any]:
    """Return the manifest of the agent with apps added and removed."""
    add = add or []
    remove = remove or []
    return changed_manifest(
        fake_agent,
        rev=rev,
        add_commands=[app_command(app) for app in add] + (extra_commands or []),
        add_metrics=[app_metric(app) for app in add],
        remove_commands=[f"app_{app.id}" for app in remove],
        remove_metrics=[f"app.{app.id}.running" for app in remove],
    )


async def start_with_apps(
    fake_agent: FakeAgent,
    entry_factory: EntryFactory,
    apps: list[AppSpec],
    *,
    running: dict[str, bool] | None = None,
    extra_commands: list[dict[str, Any]] | None = None,
    setup: bool = True,
) -> MockConfigEntry:
    """Announce ``apps`` (with their running state) and set up the entry."""
    fake_agent.set_manifest(
        apps_manifest(fake_agent, apps, extra_commands=extra_commands)
    )
    fake_agent.snapshot = {
        f"app.{app.id}.running": (running or {}).get(app.id, False) for app in apps
    }
    return await entry_factory(setup=setup)


def launcher_id(hass: HomeAssistant, agent: FakeAgent) -> str:
    """Return the entity id of the app launcher."""
    return entity_id_of(hass, "select", agent.agent_id, APP_LAUNCHER_KEY)


def running_apps_id(hass: HomeAssistant, agent: FakeAgent) -> str:
    """Return the entity id of the running-apps sensor."""
    return entity_id_of(hass, "sensor", agent.agent_id, RUNNING_APPS_KEY)


def command_launcher_id(hass: HomeAssistant, agent: FakeAgent) -> str:
    """Return the entity id of the central command launcher."""
    return entity_id_of(hass, "select", agent.agent_id, COMMAND_LAUNCHER_KEY)


def device_id_of(hass: HomeAssistant, agent: FakeAgent) -> str:
    """Return the id of the device of the PC in the device registry."""
    device = next(
        iter(
            dr.async_get(hass).async_get_devices(identifiers={(DOMAIN, agent.agent_id)})
        ),
        None,
    )
    assert device is not None
    return device.id


def device_of(hass: HomeAssistant, entity_id: str) -> dr.DeviceEntry:
    """Return the device that an entity belongs to."""
    entry = er.async_get(hass).async_get(entity_id)
    assert entry is not None
    assert entry.device_id is not None
    device = dr.async_get(hass).async_get(entry.device_id)
    assert device is not None
    return device


def apps_device_of(hass: HomeAssistant, agent: FakeAgent) -> dr.DeviceEntry | None:
    """Return the sub-device of the app switches, if there is one."""
    return next(
        iter(
            dr.async_get(hass).async_get_devices(
                identifiers={(DOMAIN, f"{agent.agent_id}_apps")}
            )
        ),
        None,
    )


def sensor_count(hass: HomeAssistant, agent: FakeAgent) -> str | None:
    """Return the state of the running-apps sensor, ``None`` if it has no state."""
    state = hass.states.get(running_apps_id(hass, agent))
    return state.state if state is not None else None


async def wait_subscribed(fake_agent: FakeAgent, app: AppSpec) -> None:
    """Wait until the agent got the subscription of the running metric of ``app``."""
    metric = f"app.{app.id}.running"
    await fake_agent.wait_for(
        lambda: any(metric in sent for sent in fake_agent.subscribed_metrics())
    )


async def wait_subscription_complete(
    fake_agent: FakeAgent, entry: MockConfigEntry
) -> None:
    """Wait until the last subscription names every metric the entities follow."""

    def complete() -> bool:
        sent = fake_agent.subscribed_metrics()
        wanted = entry.runtime_data.subscriptions.metric_ids
        return bool(sent) and set(sent[-1]) == wanted

    await fake_agent.wait_for(complete)


async def select_option(hass: HomeAssistant, entity_id: str, option: str) -> None:
    """Call ``select.select_option`` and wait for completion."""
    await hass.services.async_call(
        "select",
        "select_option",
        {"entity_id": entity_id, "option": option},
        blocking=True,
    )


async def call_app_action(
    hass: HomeAssistant, agent: FakeAgent, action: str, app_id: str
) -> None:
    """Call one of the app actions for the PC of ``agent``."""
    await hass.services.async_call(
        DOMAIN,
        action,
        {"device_id": device_id_of(hass, agent), "app_id": app_id},
        blocking=True,
    )


# -- the model of the manifest --------------------------------------------------------


def test_is_app_metric_recognises_only_running_metrics_of_apps() -> None:
    """The metric of an app is ``app.<id>.running``."""
    assert is_app_metric("app.spotify.running")
    assert not is_app_metric("app..running")
    assert not is_app_metric("app.spotify.state")
    assert not is_app_metric("cpu.usage")


def test_only_a_command_that_names_its_running_metric_is_an_app() -> None:
    """A user command called ``app_<something>`` is not an app."""
    app = CommandDescriptor(
        "app_spotify",
        "Spotify",
        control=ControlDescriptor("none", None, "app.spotify.running"),
    )
    switch = CommandDescriptor(
        "app_obs",
        "OBS",
        control=ControlDescriptor("switch", "Running", "app.obs.running"),
    )
    lookalike = CommandDescriptor(
        "app_other", "Other", control=ControlDescriptor("none")
    )
    wrong_metric = CommandDescriptor(
        "app_x", "X", control=ControlDescriptor("none", None, "app.y.running")
    )
    bare = CommandDescriptor("app_", "Bare", control=None)

    assert app_of_command(app) == ManagedApp("spotify", "Spotify")
    assert app_of_command(switch) == ManagedApp("obs", "OBS")
    assert app_of_command(lookalike) is None
    assert app_of_command(wrong_metric) is None
    assert app_of_command(bare) is None
    assert managed_apps([lookalike, switch, app]) == [
        ManagedApp("obs", "OBS"),
        ManagedApp("spotify", "Spotify"),
    ]


def test_launcher_options_are_sorted_and_disambiguated() -> None:
    """Duplicate names get ``(<id>)``; the order ignores case."""
    options = build_app_launcher_options(
        [
            ManagedApp("zed", "zed"),
            ManagedApp("b", "Alpha"),
            ManagedApp("a", "Alpha"),
            ManagedApp("obs", "OBS Studio"),
            ManagedApp("clash", "Alpha (a)"),
        ]
    )

    # The label of the app "Alpha (a)" is taken by the duplicate name of app ``a``, so
    # that one falls back to its id as well.
    assert list(options.items()) == [
        ("Alpha (a)", "a"),
        ("Alpha (a) (clash)", "clash"),
        ("Alpha (b)", "b"),
        ("OBS Studio", "obs"),
        ("zed", "zed"),
    ]


def test_resolve_app_accepts_the_id_and_the_command_id() -> None:
    """An exact id wins; ``app_<id>`` also finds the app."""
    plain = ManagedApp("spotify", "Spotify")
    prefixed = ManagedApp("app_tool", "Tool")
    apps = [plain, prefixed]

    assert resolve_app(apps, "spotify") == plain
    assert resolve_app(apps, " app_spotify ") == plain
    assert resolve_app(apps, "app_tool") == prefixed
    assert resolve_app(apps, "app_app_tool") == prefixed
    assert resolve_app(apps, "obs") is None
    assert resolve_app(apps, "app_") is None


# -- entities --------------------------------------------------------------------------


async def test_apps_without_a_switch_create_no_switch_or_binary_sensor(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Control ``none`` creates no entity, but the apps appear in the launcher."""
    await start_with_apps(fake_agent, entry_factory, [SPOTIFY, OBS])

    agent_id = fake_agent.agent_id
    for app in (SPOTIFY, OBS):
        assert find_entity_id(hass, "switch", agent_id, f"app_{app.id}") is None
        assert (
            find_entity_id(hass, "binary_sensor", agent_id, f"app.{app.id}.running")
            is None
        )
        assert find_entity_id(hass, "button", agent_id, f"app_{app.id}") is None
    assert attribute_of(hass, launcher_id(hass, fake_agent), "options") == [
        "OBS Studio",
        "Spotify",
    ]
    assert sensor_count(hass, fake_agent) is not None


async def test_apps_with_a_switch_get_the_switch_but_never_a_binary_sensor(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """A dedicated switch is opt-in; the running metric is never a binary sensor."""
    own_switch = AppSpec("spotify", "Spotify", switch=True)
    await start_with_apps(
        fake_agent, entry_factory, [own_switch, OBS], running={"spotify": True}
    )

    agent_id = fake_agent.agent_id
    switch_id = entity_id_of(hass, "switch", agent_id, "app_spotify")
    await fake_agent.wait_for(lambda: state_of(hass, switch_id) == "on")
    assert find_entity_id(hass, "switch", agent_id, "app_obs") is None
    for app in (own_switch, OBS):
        assert (
            find_entity_id(hass, "binary_sensor", agent_id, f"app.{app.id}.running")
            is None
        )
    # Both apps are in the launcher and the sensor, switch or not.
    assert attribute_of(hass, launcher_id(hass, fake_agent), "options") == [
        "OBS Studio",
        "Spotify",
    ]
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")
    assert attribute_of(hass, running_apps_id(hass, fake_agent), "total_apps") == 2


async def test_earlier_binary_sensors_of_apps_are_removed(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """The disabled binary sensor that an earlier version made for an app goes away."""
    entry = await start_with_apps(fake_agent, entry_factory, [SPOTIFY], setup=False)
    registry = er.async_get(hass)
    legacy = registry.async_get_or_create(
        "binary_sensor",
        DOMAIN,
        f"{fake_agent.agent_id}_app.spotify.running",
        config_entry=entry,
    )

    await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()

    assert registry.async_get(legacy.entity_id) is None


# -- the app launcher ------------------------------------------------------------------


async def test_launcher_toggles_the_app_and_keeps_no_state(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Choosing an app starts it when stopped and stops it when running."""
    await start_with_apps(fake_agent, entry_factory, [SPOTIFY, OBS])
    entity_id = launcher_id(hass, fake_agent)
    await wait_subscribed(fake_agent, SPOTIFY)

    await select_option(hass, entity_id, "Spotify")
    frame = fake_agent.runs[-1]
    assert frame["command"] == "app_spotify"
    assert frame["vars"] == {"Running": True}
    assert frame["wait"] is False
    assert state_of(hass, entity_id) == "unknown"

    # The app now runs; the next choice stops it, and the dropdown still shows nothing.
    await fake_agent.send_state({"app.spotify.running": True})
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")
    await select_option(hass, entity_id, "Spotify")
    assert fake_agent.runs[-1]["command"] == "app_spotify"
    assert fake_agent.runs[-1]["vars"] == {"Running": False}
    assert state_of(hass, entity_id) == "unknown"

    # Another app is not affected by the state of the first.
    await select_option(hass, entity_id, "OBS Studio")
    assert fake_agent.runs[-1]["command"] == "app_obs"
    assert fake_agent.runs[-1]["vars"] == {"Running": True}


async def test_launcher_disambiguates_duplicate_names(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Apps with the same name show their id, and the option maps to the right app."""
    first = AppSpec("browser_a", "Browser")
    second = AppSpec("browser_b", "Browser")
    await start_with_apps(fake_agent, entry_factory, [second, first, OBS])
    entity_id = launcher_id(hass, fake_agent)
    await wait_subscribed(fake_agent, second)

    assert attribute_of(hass, entity_id, "options") == [
        "Browser (browser_a)",
        "Browser (browser_b)",
        "OBS Studio",
    ]
    await select_option(hass, entity_id, "Browser (browser_b)")
    assert fake_agent.runs[-1]["command"] == "app_browser_b"


async def test_launcher_follows_the_manifest_and_leaves_no_entry_behind(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Apps appearing or vanishing update options; without apps the entity is gone."""
    entry = await start_with_apps(fake_agent, entry_factory, [SPOTIFY])
    entity_id = launcher_id(hass, fake_agent)
    sensor_id = running_apps_id(hass, fake_agent)
    assert attribute_of(hass, entity_id, "options") == ["Spotify"]

    fake_agent.set_manifest(
        apps_manifest(fake_agent, [OBS], rev=SECOND_REV),
    )
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(
        lambda: attribute_of(hass, entity_id, "options") == ["OBS Studio", "Spotify"]
    )
    assert attribute_of(hass, sensor_id, "total_apps") == 2
    assert entry.state is ConfigEntryState.LOADED

    # A renamed app shows its new name.
    renamed = AppSpec("obs", "Streaming")
    fake_agent.set_manifest(
        apps_manifest(fake_agent, [renamed], [OBS], rev=THIRD_REV),
    )
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(
        lambda: attribute_of(hass, entity_id, "options") == ["Spotify", "Streaming"]
    )

    # No apps left: launcher and sensor vanish, with their registry entries.
    fake_agent.set_manifest(
        apps_manifest(fake_agent, [], [SPOTIFY, renamed], rev=FOURTH_REV),
    )
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(
        lambda: (
            find_entity_id(hass, "select", fake_agent.agent_id, APP_LAUNCHER_KEY)
            is None
        )
    )
    await hass.async_block_till_done()
    assert hass.states.get(entity_id) is None
    assert hass.states.get(sensor_id) is None
    assert find_entity_id(hass, "sensor", fake_agent.agent_id, RUNNING_APPS_KEY) is None

    # An app that comes back brings both entities back.
    fake_agent.set_manifest(
        apps_manifest(fake_agent, [OBS], rev="eeeeeeeeeeee"),
    )
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(
        lambda: (
            find_entity_id(hass, "select", fake_agent.agent_id, APP_LAUNCHER_KEY)
            is not None
        )
    )
    assert attribute_of(hass, launcher_id(hass, fake_agent), "options") == [
        "OBS Studio"
    ]
    assert find_entity_id(hass, "sensor", fake_agent.agent_id, RUNNING_APPS_KEY)


async def test_no_apps_no_launcher_and_no_sensor(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """A PC without apps has neither entity."""
    await entry_factory()

    assert find_entity_id(hass, "select", fake_agent.agent_id, APP_LAUNCHER_KEY) is None
    assert find_entity_id(hass, "sensor", fake_agent.agent_id, RUNNING_APPS_KEY) is None


async def test_app_commands_are_not_in_the_command_launcher(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Apps have their own launcher; the command launcher keeps the other commands."""
    # An app command with a defaulted variable would pass the rules of the command
    # launcher; it is left out because it is an app.
    defaulted = app_command(OBS)
    defaulted["vars"] = [
        {"name": "Running", "type": "bool", "required": True, "default": False}
    ]
    fake_agent.set_manifest(
        changed_manifest(
            fake_agent,
            add_commands=[
                app_command(SPOTIFY),
                defaulted,
                NO_CONTROL_CMD,
                LOOKALIKE_CMD,
            ],
            add_metrics=[app_metric(SPOTIFY), app_metric(OBS)],
        )
    )
    await entry_factory()

    options = attribute_of(hass, command_launcher_id(hass, fake_agent), "options")
    assert "Spotify" not in options
    assert "OBS Studio" not in options
    # Commands that merely look like apps stay in the command launcher.
    assert "Open browser" in options
    assert "Lookalike" in options
    assert attribute_of(hass, launcher_id(hass, fake_agent), "options") == [
        "OBS Studio",
        "Spotify",
    ]


# -- the running-apps sensor -----------------------------------------------------------


async def test_running_apps_sensor_follows_the_running_state(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """The state is the number of running apps; the attributes name them."""
    await start_with_apps(
        fake_agent, entry_factory, [SPOTIFY, OBS], running={"spotify": True}
    )
    entity_id = running_apps_id(hass, fake_agent)

    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")
    assert attribute_of(hass, entity_id, "running_apps") == ["Spotify"]
    assert attribute_of(hass, entity_id, "running_app_ids") == ["spotify"]
    assert attribute_of(hass, entity_id, "total_apps") == 2

    await fake_agent.send_state({"app.obs.running": True})
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "2")
    assert attribute_of(hass, entity_id, "running_apps") == ["OBS Studio", "Spotify"]
    assert attribute_of(hass, entity_id, "running_app_ids") == ["obs", "spotify"]

    await fake_agent.send_state({"app.spotify.running": False})
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")
    assert attribute_of(hass, entity_id, "running_apps") == ["OBS Studio"]
    assert attribute_of(hass, entity_id, "running_app_ids") == ["obs"]

    await fake_agent.send_state({"app.obs.running": False})
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "0")
    assert attribute_of(hass, entity_id, "running_apps") == []
    assert attribute_of(hass, entity_id, "running_app_ids") == []
    assert attribute_of(hass, entity_id, "total_apps") == 2


async def test_running_apps_sensor_follows_apps_that_come_and_go(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """A new app is counted from its first value; a removed app is not counted."""
    await start_with_apps(
        fake_agent, entry_factory, [SPOTIFY], running={"spotify": True}
    )
    entity_id = running_apps_id(hass, fake_agent)
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")

    fake_agent.snapshot = {"app.spotify.running": True, "app.obs.running": True}
    fake_agent.set_manifest(apps_manifest(fake_agent, [OBS], rev=SECOND_REV))
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "2")
    assert attribute_of(hass, entity_id, "total_apps") == 2
    assert attribute_of(hass, entity_id, "running_app_ids") == ["obs", "spotify"]

    fake_agent.set_manifest(apps_manifest(fake_agent, [], [SPOTIFY], rev=THIRD_REV))
    await fake_agent.send_manifest_changed()
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")
    assert attribute_of(hass, entity_id, "total_apps") == 1
    assert attribute_of(hass, entity_id, "running_app_ids") == ["obs"]


async def test_switch_and_sensor_of_the_same_app_both_get_their_state_at_setup(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """The running-apps sensor and the app switch share the metric from the start."""
    own_switch = AppSpec("spotify", "Spotify", switch=True)
    await start_with_apps(
        fake_agent,
        entry_factory,
        [own_switch, OBS],
        running={"spotify": False, "obs": True},
    )
    switch_id = entity_id_of(hass, "switch", fake_agent.agent_id, "app_spotify")

    await fake_agent.wait_for(lambda: state_of(hass, switch_id) == "off")
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")

    await fake_agent.send_state({"app.spotify.running": True})
    await fake_agent.wait_for(lambda: state_of(hass, switch_id) == "on")
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "2")
    sensor_id = running_apps_id(hass, fake_agent)
    assert attribute_of(hass, sensor_id, "running_app_ids") == ["obs", "spotify"]


@pytest.mark.parametrize(
    ("running", "expected"),
    [(True, "on"), (False, "off"), (None, "unavailable")],
)
async def test_a_switch_exposed_later_starts_with_the_known_running_state(
    hass: HomeAssistant,
    fake_agent: FakeAgent,
    entry_factory: EntryFactory,
    running: bool | None,
    expected: str,
) -> None:
    """``ExposeToHa`` turned on for an app the running-apps sensor follows already.

    The metric of the new switch is subscribed already, so the agent sends no new
    snapshot; the switch starts from the value that arrived before instead of
    ``unknown``.
    """
    entry = await start_with_apps(
        fake_agent, entry_factory, [SPOTIFY], running={"spotify": True}
    )
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")
    # The platforms may register their metrics in more than one debounce window, so
    # count only after the agent got the subscription of all of them.
    await wait_subscription_complete(fake_agent, entry)
    if running is not True:
        await fake_agent.send_state({"app.spotify.running": running})
        await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "0")
    subscribe_requests = len(fake_agent.subscribed_metrics())

    own_switch = AppSpec("spotify", "Spotify", switch=True)
    fake_agent.set_manifest(
        apps_manifest(fake_agent, [own_switch], [SPOTIFY], rev=SECOND_REV)
    )
    await fake_agent.send_manifest_changed()
    agent_id = fake_agent.agent_id

    def switch_added() -> bool:
        found = find_entity_id(hass, "switch", agent_id, "app_spotify")
        return found is not None and hass.states.get(found) is not None

    await fake_agent.wait_for(switch_added)
    await hass.async_block_till_done()

    switch_id = entity_id_of(hass, "switch", agent_id, "app_spotify")
    assert state_of(hass, switch_id) == expected
    # Nothing new was subscribed, so nothing else could have filled the switch.
    await asyncio.sleep(0.3)
    assert len(fake_agent.subscribed_metrics()) == subscribe_requests
    assert state_of(hass, switch_id) == expected


async def test_running_apps_sensor_is_unavailable_while_the_agent_is_away(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Like every entity of the PC, the sensor is unavailable without the agent."""
    await start_with_apps(fake_agent, entry_factory, [SPOTIFY])
    entity_id = running_apps_id(hass, fake_agent)
    assert state_of(hass, entity_id) != "unavailable"

    await fake_agent.send_bye("shutdown")
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "unavailable")


# -- the actions -----------------------------------------------------------------------


async def test_actions_are_registered(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """The three actions exist once the integration is set up."""
    await entry_factory()

    for action in ("start_app", "stop_app", "toggle_app"):
        assert hass.services.has_service(DOMAIN, action)


async def test_start_and_stop_work_without_any_entity_of_the_app(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """An app without a switch is started and stopped through the actions."""
    await start_with_apps(fake_agent, entry_factory, [SPOTIFY])

    await call_app_action(hass, fake_agent, "start_app", "spotify")
    frame = fake_agent.runs[-1]
    assert frame["command"] == "app_spotify"
    assert frame["vars"] == {"Running": True}
    assert frame["wait"] is False

    await call_app_action(hass, fake_agent, "stop_app", "spotify")
    frame = fake_agent.runs[-1]
    assert frame["command"] == "app_spotify"
    assert frame["vars"] == {"Running": False}
    assert frame["wait"] is False


async def test_actions_accept_the_id_of_the_command(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """``app_spotify`` is as good as ``spotify``."""
    await start_with_apps(fake_agent, entry_factory, [SPOTIFY])

    await call_app_action(hass, fake_agent, "start_app", "app_spotify")

    assert fake_agent.runs[-1]["command"] == "app_spotify"
    assert fake_agent.runs[-1]["vars"] == {"Running": True}


async def test_actions_control_an_app_that_has_a_switch(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """The actions do not care whether the app has a dedicated switch."""
    await start_with_apps(
        fake_agent, entry_factory, [AppSpec("spotify", "Spotify", switch=True)]
    )

    await call_app_action(hass, fake_agent, "start_app", "spotify")

    assert fake_agent.runs[-1]["command"] == "app_spotify"
    assert fake_agent.runs[-1]["vars"] == {"Running": True}


async def test_toggle_inverts_the_live_state(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """A stopped app is started, a running app is stopped."""
    await start_with_apps(fake_agent, entry_factory, [SPOTIFY])
    await wait_subscribed(fake_agent, SPOTIFY)

    await call_app_action(hass, fake_agent, "toggle_app", "spotify")
    assert fake_agent.runs[-1]["vars"] == {"Running": True}

    await fake_agent.send_state({"app.spotify.running": True})
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "1")
    await call_app_action(hass, fake_agent, "toggle_app", "spotify")
    assert fake_agent.runs[-1]["command"] == "app_spotify"
    assert fake_agent.runs[-1]["vars"] == {"Running": False}
    assert fake_agent.runs[-1]["wait"] is False

    await fake_agent.send_state({"app.spotify.running": False})
    await fake_agent.wait_for(lambda: sensor_count(hass, fake_agent) == "0")
    await call_app_action(hass, fake_agent, "toggle_app", "app_spotify")
    assert fake_agent.runs[-1]["vars"] == {"Running": True}


@pytest.mark.parametrize("action", ["start_app", "stop_app", "toggle_app"])
async def test_an_app_that_is_not_enabled_is_refused(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory, action: str
) -> None:
    """An unknown app (or one the agent does not announce) raises a clear error."""
    await start_with_apps(fake_agent, entry_factory, [SPOTIFY])
    runs = len(fake_agent.runs)

    with pytest.raises(ServiceValidationError) as error:
        await call_app_action(hass, fake_agent, action, "does_not_exist")

    assert error.value.translation_domain == DOMAIN
    assert error.value.translation_key == "app_not_found"
    assert error.value.translation_placeholders is not None
    assert error.value.translation_placeholders["app_id"] == "does_not_exist"
    assert len(fake_agent.runs) == runs


async def test_actions_do_not_start_a_user_command_that_looks_like_an_app(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Only real apps can be controlled through the app actions."""
    await start_with_apps(
        fake_agent, entry_factory, [SPOTIFY], extra_commands=[LOOKALIKE_CMD]
    )

    with pytest.raises(ServiceValidationError) as error:
        await call_app_action(hass, fake_agent, "start_app", "lookalike")

    assert error.value.translation_key == "app_not_found"


# -- the sub-device --------------------------------------------------------------------


async def test_app_switches_belong_to_the_pc_by_default(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Without the option nothing changes: every switch is on the device of the PC."""
    own_switch = AppSpec("spotify", "Spotify", switch=True)
    await start_with_apps(
        fake_agent, entry_factory, [own_switch], extra_commands=[SWITCH_CMD]
    )

    app_switch = entity_id_of(hass, "switch", fake_agent.agent_id, "app_spotify")
    other_switch = entity_id_of(hass, "switch", fake_agent.agent_id, "set_mute")
    main = device_id_of(hass, fake_agent)
    assert device_of(hass, app_switch).id == main
    assert device_of(hass, other_switch).id == main
    assert apps_device_of(hass, fake_agent) is None


async def test_app_switches_move_to_a_sub_device_when_the_option_is_on(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Only the dedicated app switches go to the device ``<PC> Apps``."""
    own_switch = AppSpec("spotify", "Spotify", switch=True)
    entry = await start_with_apps(
        fake_agent,
        entry_factory,
        [own_switch, OBS],
        extra_commands=[SWITCH_CMD],
        setup=False,
    )
    hass.config_entries.async_update_entry(entry, options={CONF_APPS_SUB_DEVICE: True})
    await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()

    agent_id = fake_agent.agent_id
    main = device_id_of(hass, fake_agent)
    app_switch = entity_id_of(hass, "switch", agent_id, "app_spotify")
    sub_device = device_of(hass, app_switch)
    assert sub_device.identifiers == {(DOMAIN, f"{agent_id}_apps")}
    assert sub_device.via_device_id == main
    assert sub_device.name == f"{fake_agent.agent_name} Apps"
    assert sub_device.id != main
    # Everything else stays on the PC.
    assert (
        device_of(hass, entity_id_of(hass, "switch", agent_id, "set_mute")).id == main
    )
    assert device_of(hass, launcher_id(hass, fake_agent)).id == main
    assert device_of(hass, running_apps_id(hass, fake_agent)).id == main


async def test_an_app_without_a_switch_creates_no_sub_device(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """The sub-device exists only for dedicated switches."""
    entry = await start_with_apps(fake_agent, entry_factory, [SPOTIFY], setup=False)
    hass.config_entries.async_update_entry(entry, options={CONF_APPS_SUB_DEVICE: True})
    await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()

    assert apps_device_of(hass, fake_agent) is None
    assert find_entity_id(hass, "select", fake_agent.agent_id, APP_LAUNCHER_KEY)


async def test_the_option_is_stored_by_the_options_flow(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """The option is off by default and can be switched on."""
    entry = await entry_factory()

    form = await hass.config_entries.options.async_init(entry.entry_id)
    assert form["type"] is FlowResultType.FORM
    done = await hass.config_entries.options.async_configure(form["flow_id"], {})
    assert done["type"] is FlowResultType.CREATE_ENTRY
    assert entry.options[CONF_APPS_SUB_DEVICE] is False
    assert entry.options[CONF_BROADCAST] == DEFAULT_BROADCAST

    form = await hass.config_entries.options.async_init(entry.entry_id)
    done = await hass.config_entries.options.async_configure(
        form["flow_id"], {CONF_BROADCAST: "192.168.1.255", CONF_APPS_SUB_DEVICE: True}
    )
    assert done["type"] is FlowResultType.CREATE_ENTRY
    assert entry.options[CONF_APPS_SUB_DEVICE] is True
    assert entry.options[CONF_BROADCAST] == "192.168.1.255"
    await hass.async_block_till_done()


async def test_changing_the_option_moves_the_switches_and_cleans_up(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Switching the option on and off reloads the entry and moves the switches."""
    own_switch = AppSpec("spotify", "Spotify", switch=True)
    entry = await start_with_apps(fake_agent, entry_factory, [own_switch])
    switch_id = entity_id_of(hass, "switch", fake_agent.agent_id, "app_spotify")
    main = device_id_of(hass, fake_agent)
    assert device_of(hass, switch_id).id == main

    form = await hass.config_entries.options.async_init(entry.entry_id)
    await hass.config_entries.options.async_configure(
        form["flow_id"],
        {CONF_BROADCAST: DEFAULT_BROADCAST, CONF_APPS_SUB_DEVICE: True},
    )
    await hass.async_block_till_done()

    assert entry.state is ConfigEntryState.LOADED
    assert device_of(hass, switch_id).identifiers == {
        (DOMAIN, f"{fake_agent.agent_id}_apps")
    }

    form = await hass.config_entries.options.async_init(entry.entry_id)
    await hass.config_entries.options.async_configure(
        form["flow_id"],
        {CONF_BROADCAST: DEFAULT_BROADCAST, CONF_APPS_SUB_DEVICE: False},
    )
    await hass.async_block_till_done()

    assert entry.state is ConfigEntryState.LOADED
    assert device_of(hass, switch_id).id == main
    assert apps_device_of(hass, fake_agent) is None


async def test_changing_only_the_broadcast_address_does_not_reload_the_entry(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Only the option for the sub-device needs a reload."""
    entry = await start_with_apps(fake_agent, entry_factory, [SPOTIFY])
    runtime = entry.runtime_data

    hass.config_entries.async_update_entry(
        entry, options={CONF_BROADCAST: "192.168.1.255"}
    )
    await hass.async_block_till_done()

    assert entry.state is ConfigEntryState.LOADED
    assert entry.runtime_data is runtime


async def test_actions_accept_the_sub_device_of_the_apps(
    hass: HomeAssistant, fake_agent: FakeAgent, entry_factory: EntryFactory
) -> None:
    """Picking the sub-device as the target still reaches the PC."""
    own_switch = AppSpec("spotify", "Spotify", switch=True)
    entry = await start_with_apps(fake_agent, entry_factory, [own_switch], setup=False)
    hass.config_entries.async_update_entry(entry, options={CONF_APPS_SUB_DEVICE: True})
    await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()
    sub_device = apps_device_of(hass, fake_agent)
    assert sub_device is not None

    await hass.services.async_call(
        DOMAIN,
        "start_app",
        {"device_id": sub_device.id, "app_id": "spotify"},
        blocking=True,
    )

    assert fake_agent.runs[-1]["command"] == "app_spotify"
    assert fake_agent.runs[-1]["vars"] == {"Running": True}
