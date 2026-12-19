"""Switch platform: commands with a boolean variable (PLAN.md S06, S10)."""

from typing import Any

from homeassistant.components.switch import SwitchEntity
from homeassistant.core import HomeAssistant
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from .apps import apps_device_info, release_apps_device
from .binary_sensor import convert_state
from .const import CONF_APPS_SUB_DEVICE
from .entity import (
    QoffeeAutomatCommandEntity,
    async_setup_agents,
    async_setup_command_platform,
    find_variable,
)
from .managed_apps import app_of_command
from .protocol import (
    CommandDescriptor,
    ControlDescriptor,
    MetricValue,
    VariableDescriptor,
)
from .runtime import (
    OnUnload,
    QoffeeAutomatConfigEntry,
    QoffeeAutomatRuntimeData,
)

# Commands are started one after the other per platform.
PARALLEL_UPDATES = 1


def _build(
    hass: HomeAssistant,
    entry_id: str,
    runtime: QoffeeAutomatRuntimeData,
    descriptor: CommandDescriptor,
    control: ControlDescriptor,
    *,
    apps_sub_device: bool = False,
) -> QoffeeAutomatSwitch | None:
    variable = find_variable(descriptor, control, frozenset({"bool"}))
    if variable is None:
        return None
    return QoffeeAutomatSwitch(
        hass,
        entry_id,
        runtime,
        descriptor,
        control,
        variable,
        apps_sub_device=apps_sub_device,
    )


async def async_setup_entry(
    hass: HomeAssistant,
    entry: QoffeeAutomatConfigEntry,
    async_add_entities: AddConfigEntryEntitiesCallback,
) -> None:
    """Set up the switches of the commands in the manifest.

    The option ``apps_sub_device`` puts the dedicated switches of managed apps on a
    device of their own (T725); a change of the option reloads the entry.
    """
    apps_sub_device = bool(entry.options.get(CONF_APPS_SUB_DEVICE, False))
    if not apps_sub_device:

        async def release(runtime: QoffeeAutomatRuntimeData, _: OnUnload) -> None:
            # The option is off: no sub-device, so the switches belong to the PC again.
            release_apps_device(hass, entry.entry_id, runtime.agent_id)

        await async_setup_agents(entry, release)

    def build(
        runtime: QoffeeAutomatRuntimeData,
        descriptor: CommandDescriptor,
        control: ControlDescriptor,
    ) -> QoffeeAutomatSwitch | None:
        return _build(
            hass,
            entry.entry_id,
            runtime,
            descriptor,
            control,
            apps_sub_device=apps_sub_device,
        )

    await async_setup_command_platform(entry, async_add_entities, "switch", build)


class QoffeeAutomatSwitch(QoffeeAutomatCommandEntity, SwitchEntity):
    """On runs the command with ``true``, off with ``false``."""

    def __init__(
        self,
        hass: HomeAssistant,
        entry_id: str,
        runtime: QoffeeAutomatRuntimeData,
        descriptor: CommandDescriptor,
        control: ControlDescriptor,
        variable: VariableDescriptor,
        *,
        apps_sub_device: bool = False,
    ) -> None:
        """Create the switch that sets ``variable``.

        The switch of a managed app belongs to the apps sub-device when
        ``apps_sub_device`` is set; every other switch belongs to the PC.
        """
        super().__init__(runtime, descriptor, control)
        self._variable = variable.name
        self._attr_assumed_state = control.state_metric is None
        if apps_sub_device and app_of_command(descriptor) is not None:
            self._attr_device_info = apps_device_info(hass, entry_id, runtime)

    def _apply_value(self, value: MetricValue) -> None:
        self._attr_is_on = convert_state(self.descriptor.id, value)

    async def async_turn_on(self, **kwargs: Any) -> None:
        """Run the command with ``true``."""
        await self._async_run_and_show(self._variable, True)

    async def async_turn_off(self, **kwargs: Any) -> None:
        """Run the command with ``false``."""
        await self._async_run_and_show(self._variable, False)
