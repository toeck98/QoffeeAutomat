"""Select platform: enum command entities and command launcher (S06, S10)."""

from collections import Counter
from collections.abc import Iterable

from homeassistant.components.select import SelectEntity
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import ServiceValidationError
from homeassistant.helpers import entity_registry as er
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from .apps import async_toggle_app, find_app
from .commands import async_run_command
from .const import (
    APP_LAUNCHER_KEY,
    COMMAND_LAUNCHER_KEY,
    DOMAIN,
    SYSTEM_COMMAND_PREFIX,
)
from .entity import (
    QoffeeAutomatCommandEntity,
    QoffeeAutomatEntity,
    async_setup_agents,
    async_setup_command_platform,
    find_variable,
)
from .managed_apps import app_of_command, build_app_launcher_options, managed_apps
from .manifest_manager import ManifestDiff, unique_id
from .protocol import (
    CommandDescriptor,
    ControlDescriptor,
    MetricValue,
    VariableDescriptor,
)
from .runtime import OnUnload, QoffeeAutomatConfigEntry, QoffeeAutomatRuntimeData

# Commands are started one after the other per platform.
PARALLEL_UPDATES = 1

# Control types that remain eligible for the central command launcher.
_LAUNCHER_CONTROL_TYPES = frozenset({"none", "button"})


def _is_launcher_eligible(command: CommandDescriptor) -> bool:
    """Return whether ``command`` can be run from the central command launcher."""
    if command.id.startswith(SYSTEM_COMMAND_PREFIX):
        return False
    # Managed apps have their own launcher (T725).
    if app_of_command(command) is not None:
        return False
    if command.control is not None and (
        command.control.type not in _LAUNCHER_CONTROL_TYPES
    ):
        return False
    return not any(var.required and var.default is None for var in command.vars)


def build_command_launcher_options(
    commands: Iterable[CommandDescriptor],
) -> dict[str, str]:
    """Build ``option label -> command id`` for eligible commands.

    Duplicate display names are disambiguated with ``" (<id>)"``.
    """
    eligible = [cmd for cmd in commands if _is_launcher_eligible(cmd)]
    name_counts = Counter(cmd.name for cmd in eligible)
    candidates: list[tuple[str, str]] = []
    used_labels: set[str] = set()
    for cmd in sorted(eligible, key=lambda item: (item.name.casefold(), item.id)):
        label = f"{cmd.name} ({cmd.id})" if name_counts[cmd.name] > 1 else cmd.name
        if label in used_labels:
            label = f"{cmd.name} ({cmd.id})"
        used_labels.add(label)
        candidates.append((label, cmd.id))
    return dict(sorted(candidates, key=lambda item: (item[0].casefold(), item[1])))


def _build(
    runtime: QoffeeAutomatRuntimeData,
    descriptor: CommandDescriptor,
    control: ControlDescriptor,
) -> QoffeeAutomatSelect | None:
    variable = find_variable(descriptor, control, frozenset({"enum"}))
    if variable is None or not variable.options:
        return None
    return QoffeeAutomatSelect(runtime, descriptor, control, variable)


async def async_setup_entry(
    hass: HomeAssistant,
    entry: QoffeeAutomatConfigEntry,
    async_add_entities: AddConfigEntryEntitiesCallback,
) -> None:
    """Set up select command entities and the central command launcher (T720)."""
    await async_setup_command_platform(entry, async_add_entities, "select", _build)

    async def setup_launcher(
        runtime: QoffeeAutomatRuntimeData, on_unload: OnUnload
    ) -> None:
        launcher: QoffeeAutomatCommandLauncherSelect | None = None

        async def apply(diff: ManifestDiff) -> None:
            nonlocal launcher
            options_map = build_command_launcher_options(
                runtime.manifest_manager.manifest.commands
            )
            if options_map:
                if launcher is None:
                    launcher = QoffeeAutomatCommandLauncherSelect(runtime, options_map)
                    async_add_entities([launcher])
                else:
                    launcher.update_options(options_map)
            else:
                if launcher is not None:
                    await launcher.async_discard()
                    launcher = None
                # Remove any leftover registry entry when no eligible commands remain.
                registry = er.async_get(hass)
                if entity_id := registry.async_get_entity_id(
                    "select", DOMAIN, unique_id(runtime.agent_id, COMMAND_LAUNCHER_KEY)
                ):
                    registry.async_remove(entity_id)

        on_unload(await runtime.manifest_manager.async_add_listener(apply))

    await async_setup_agents(entry, setup_launcher)

    async def setup_app_launcher(
        runtime: QoffeeAutomatRuntimeData, on_unload: OnUnload
    ) -> None:
        app_launcher: QoffeeAutomatAppLauncherSelect | None = None

        async def apply(diff: ManifestDiff) -> None:
            nonlocal app_launcher
            options_map = build_app_launcher_options(
                managed_apps(runtime.manifest_manager.manifest.commands)
            )
            if options_map:
                if app_launcher is None:
                    app_launcher = QoffeeAutomatAppLauncherSelect(runtime, options_map)
                    async_add_entities([app_launcher])
                else:
                    app_launcher.update_options(options_map)
            else:
                if app_launcher is not None:
                    await app_launcher.async_discard()
                    app_launcher = None
                # Remove any leftover registry entry when no apps remain.
                registry = er.async_get(hass)
                if entity_id := registry.async_get_entity_id(
                    "select", DOMAIN, unique_id(runtime.agent_id, APP_LAUNCHER_KEY)
                ):
                    registry.async_remove(entity_id)

        on_unload(await runtime.manifest_manager.async_add_listener(apply))

    await async_setup_agents(entry, setup_app_launcher)


class QoffeeAutomatCommandLauncherSelect(QoffeeAutomatEntity, SelectEntity):
    """Central stateless dropdown to run any eligible user command (T720, D-051)."""

    _attr_translation_key = "command_launcher"

    def __init__(
        self,
        runtime: QoffeeAutomatRuntimeData,
        options_map: dict[str, str],
    ) -> None:
        """Create the central command launcher entity."""
        super().__init__(runtime, COMMAND_LAUNCHER_KEY)
        self._options_map: dict[str, str] = dict(options_map)
        self._attr_options = list(self._options_map)
        self._attr_current_option = None

    @property
    def current_option(self) -> str | None:
        """Always ``None`` so the same command can be triggered repeatedly."""
        return None

    def update_options(self, options_map: dict[str, str]) -> None:
        """Update the available command options and write state if added."""
        if options_map == self._options_map:
            return
        self._options_map = dict(options_map)
        self._attr_options = list(self._options_map)
        self.async_refresh()

    async def async_select_option(self, option: str) -> None:
        """Trigger the selected command and keep ``current_option`` as ``None``."""
        command_id = self._options_map.get(option)
        if command_id is None:
            raise ServiceValidationError(
                translation_domain=DOMAIN,
                translation_key="command_rejected",
                translation_placeholders={
                    "command": option,
                    "message": "Unknown command option.",
                },
            )
        await async_run_command(self._runtime, command_id, None, wait=False)
        self._attr_current_option = None
        self.async_write_ha_state()


class QoffeeAutomatAppLauncherSelect(QoffeeAutomatEntity, SelectEntity):
    """Central stateless dropdown to start or stop any managed app (T725).

    Choosing an app starts it if it is stopped and stops it if it runs. The entity keeps
    no state, so the same app can be chosen again right away.
    """

    _attr_translation_key = "app_launcher"

    def __init__(
        self,
        runtime: QoffeeAutomatRuntimeData,
        options_map: dict[str, str],
    ) -> None:
        """Create the central app launcher entity."""
        super().__init__(runtime, APP_LAUNCHER_KEY)
        self._options_map: dict[str, str] = dict(options_map)
        self._attr_options = list(self._options_map)
        self._attr_current_option = None

    @property
    def current_option(self) -> str | None:
        """Always ``None`` so the same app can be toggled repeatedly."""
        return None

    def update_options(self, options_map: dict[str, str]) -> None:
        """Update the available apps and write state if added."""
        if options_map == self._options_map:
            return
        self._options_map = dict(options_map)
        self._attr_options = list(self._options_map)
        self.async_refresh()

    async def async_select_option(self, option: str) -> None:
        """Toggle the selected app and keep ``current_option`` as ``None``."""
        app_id = self._options_map.get(option)
        if app_id is None:
            raise ServiceValidationError(
                translation_domain=DOMAIN,
                translation_key="app_not_found",
                translation_placeholders={"app_id": option, "name": self._runtime.name},
            )
        await async_toggle_app(self._runtime, find_app(self._runtime, app_id))
        self._attr_current_option = None
        self.async_write_ha_state()


class QoffeeAutomatSelect(QoffeeAutomatCommandEntity, SelectEntity):
    """Selecting an option runs the command with that option."""

    def __init__(
        self,
        runtime: QoffeeAutomatRuntimeData,
        descriptor: CommandDescriptor,
        control: ControlDescriptor,
        variable: VariableDescriptor,
    ) -> None:
        """Create the select that sets ``variable``; its options are the choices."""
        super().__init__(runtime, descriptor, control)
        self._variable = variable.name
        self._attr_options = list(variable.options or ())
        self._attr_assumed_state = control.state_metric is None

    def _apply_value(self, value: MetricValue) -> None:
        # A value that is not one of the options (a newer agent) shows as unknown.
        if isinstance(value, str) and value in self._attr_options:
            self._attr_current_option = value
        else:
            self._attr_current_option = None

    async def async_select_option(self, option: str) -> None:
        """Run the command with the chosen option."""
        await self._async_run_and_show(self._variable, option)
