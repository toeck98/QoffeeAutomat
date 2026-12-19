"""Start, stop and toggle the managed apps of a PC (PLAN.md S06, S10, T725).

The launcher select and the ``start_app``, ``stop_app`` and ``toggle_app`` actions all
go through this module. An app is started or stopped by running its command ``app_<id>``
with the variable ``Running``; whether it runs is read from the metric
``app.<id>.running``.
"""

import asyncio

from homeassistant.core import HomeAssistant
from homeassistant.exceptions import HomeAssistantError, ServiceValidationError
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers import entity_registry as er
from homeassistant.helpers.device_registry import DeviceInfo

from .commands import async_run_command
from .const import APP_STATE_TIMEOUT, APP_VARIABLE, DOMAIN, MANUFACTURER
from .managed_apps import (
    ManagedApp,
    apps_device_identifier,
    managed_apps,
    resolve_app,
)
from .protocol import MetricValue
from .runtime import QoffeeAutomatRuntimeData


class _RunningCapture:
    """A metric consumer that keeps the boolean values that arrive."""

    def __init__(self) -> None:
        self.value: bool | None = None
        self.arrived = asyncio.Event()

    def handle_value(self, value: MetricValue) -> None:
        """Remember a value and wake the waiter up."""
        if isinstance(value, bool):
            self.value = value
            self.arrived.set()


def find_app(runtime: QoffeeAutomatRuntimeData, reference: str) -> ManagedApp:
    """Return the app of the PC that ``reference`` (``<id>`` or ``app_<id>``) names.

    Raises :class:`ServiceValidationError` if the PC has no such app (an app that is
    disabled is not in the manifest either).
    """
    apps = managed_apps(runtime.manifest_manager.manifest.commands)
    app = resolve_app(apps, reference)
    if app is None:
        raise ServiceValidationError(
            translation_domain=DOMAIN,
            translation_key="app_not_found",
            translation_placeholders={
                "app_id": reference,
                "name": runtime.name,
            },
        )
    return app


async def async_app_running(runtime: QoffeeAutomatRuntimeData, app: ManagedApp) -> bool:
    """Return whether the app is running now.

    The value that the running-apps sensor already follows is used when there is one.
    Otherwise the metric is subscribed for the moment and the call waits for its value,
    so the action also works when that sensor is disabled.
    """
    subscriptions = runtime.subscriptions
    if app.metric_id in subscriptions.metric_ids:
        known = subscriptions.last_value(app.metric_id)
        if isinstance(known, bool):
            return known
    capture = _RunningCapture()
    remove = subscriptions.register(app.metric_id, capture)
    try:
        async with asyncio.timeout(APP_STATE_TIMEOUT):
            await capture.arrived.wait()
    except TimeoutError:
        raise HomeAssistantError(
            translation_domain=DOMAIN,
            translation_key="app_state_unknown",
            translation_placeholders={"name": app.name},
        ) from None
    finally:
        remove()
    return bool(capture.value)


async def async_set_app_running(
    runtime: QoffeeAutomatRuntimeData,
    app: ManagedApp,
    *,
    running: bool,
    user_id: str | None = None,
) -> None:
    """Start (``True``) or stop (``False``) the app without waiting for the result."""
    await async_run_command(
        runtime,
        app.command_id,
        {APP_VARIABLE: running},
        wait=False,
        user_id=user_id,
    )


async def async_toggle_app(
    runtime: QoffeeAutomatRuntimeData,
    app: ManagedApp,
    *,
    user_id: str | None = None,
) -> bool:
    """Start the app if it is stopped and stop it if it runs; return the new wish."""
    wanted = not await async_app_running(runtime, app)
    await async_set_app_running(runtime, app, running=wanted, user_id=user_id)
    return wanted


def apps_device_info(
    hass: HomeAssistant, entry_id: str, runtime: QoffeeAutomatRuntimeData
) -> DeviceInfo:
    """Return the device of the dedicated app switches (option ``apps_sub_device``).

    It belongs to the device of the PC through ``via_device_id``.
    """
    info = DeviceInfo(
        identifiers={apps_device_identifier(runtime.agent_id)},
        name=f"{runtime.name or runtime.agent_id} Apps",
        manufacturer=MANUFACTURER,
    )
    pc_device = dr.async_get(hass).async_get_device_by_identifier(
        (DOMAIN, runtime.agent_id), entry_id
    )
    if pc_device is not None:
        info["via_device_id"] = pc_device.id
    return info


def release_apps_device(hass: HomeAssistant, entry_id: str, agent_id: str) -> None:
    """Take the app switches off the sub-device and delete the device.

    Called while the option is off: the switches then belong to the device of the PC
    again, and the device that the option created is of no use any more. Nothing happens
    unless the device of the PC exists to take the entities over.
    """
    devices = dr.async_get(hass)
    apps_device = devices.async_get_device_by_identifier(
        apps_device_identifier(agent_id), entry_id
    )
    pc_device = devices.async_get_device_by_identifier((DOMAIN, agent_id), entry_id)
    if apps_device is None or pc_device is None:
        return
    entities = er.async_get(hass)
    for entry in er.async_entries_for_device(
        entities, apps_device.id, include_disabled_entities=True
    ):
        entities.async_update_entity(entry.entity_id, device_id=pc_device.id)
    devices.async_remove_device(apps_device.id)
