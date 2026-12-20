"""The QoffeeAutomat integration (docs/plan/PLAN.md S07, S10, S20)."""

import logging
from functools import partial

from homeassistant.const import CONF_HOST, CONF_PORT, Platform
from homeassistant.core import HomeAssistant, callback
from homeassistant.exceptions import (
    ConfigEntryAuthFailed,
    ConfigEntryError,
    ConfigEntryNotReady,
)
from homeassistant.helpers import config_validation as cv
from homeassistant.helpers import device_registry as dr
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.typing import ConfigType
from homeassistant.loader import async_get_integration

from .client import (
    AuthenticationError,
    CannotConnectError,
    CertificateMismatchError,
    DirectLinkDeniedError,
    QoffeeLinkClient,
    QoffeeLinkError,
    ReverseLinkClient,
    UnsupportedProtocolError,
)
from .const import (
    CONF_APPS_SUB_DEVICE,
    CONF_FINGERPRINT,
    CONF_HUB,
    CONF_LAST_BOOT_ID,
    CONF_REVERSE,
    CONF_REVERSE_TOKEN_HASH,
    CONF_TOKEN,
    DOMAIN,
    MANUFACTURER,
    MODEL,
)
from .entity import async_load_translation_keys
from .fleet import async_setup_hub_entry
from .manifest_manager import ManifestManager
from .protocol import ProtocolError
from .repairs import (
    async_create_direct_link_denied_issue,
    async_create_protocol_mismatch_issue,
    async_delete_direct_link_denied_issue,
    async_delete_direct_route_issues,
    async_delete_protocol_mismatch_issue,
)
from .reverse import async_ensure_view, async_get_reverse_links
from .routes import async_adopt_agent, loaded_fleets
from .runtime import (
    ConnectionState,
    QoffeeAutomatConfigEntry,
    QoffeeAutomatRuntimeData,
    SubscriptionManager,
    entry_broadcast,
    entry_macs,
)
from .services import async_setup_services

_LOGGER = logging.getLogger(__name__)

PLATFORMS: list[Platform] = [
    Platform.BINARY_SENSOR,
    Platform.BUTTON,
    Platform.EVENT,
    Platform.MEDIA_PLAYER,
    Platform.NOTIFY,
    Platform.NUMBER,
    Platform.SELECT,
    Platform.SENSOR,
    Platform.SWITCH,
    Platform.TEXT,
    Platform.UPDATE,
]

CONFIG_SCHEMA = cv.config_entry_only_config_schema(DOMAIN)


async def async_setup(hass: HomeAssistant, config: ConfigType) -> bool:
    """Register the actions of the integration and the tokens of reverse entries.

    The reverse entries are set up one after the other, but the agents that belong to
    them start dialling the moment Home Assistant is up. The endpoint therefore has to
    know every token from the start; an entry that is not set up yet only makes the
    agent wait (HTTP 503), a token that nobody knows is rejected for good (HTTP 401).
    """
    async_setup_services(hass)
    links = async_get_reverse_links(hass)
    for entry in hass.config_entries.async_entries(DOMAIN):
        if entry.data.get(CONF_REVERSE):
            links.know(entry.entry_id, entry.data[CONF_REVERSE_TOKEN_HASH])
    if links.has_entries:
        async_ensure_view(hass)
    return True


def _store_boot_id(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry, boot_id: str
) -> None:
    """Remember the boot id of the agent in the config entry."""
    hass.config_entries.async_update_entry(
        entry, data={**entry.data, CONF_LAST_BOOT_ID: boot_id}
    )


@callback
def _on_direct_link_denied(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry, denied: bool
) -> None:
    """Show or remove the issue of a direct link that the hub of the PC forbids."""
    if denied and entry.unique_id:
        async_create_direct_link_denied_issue(
            hass, entry.entry_id, entry.unique_id, entry.title
        )
    else:
        async_delete_direct_link_denied_issue(hass, entry.entry_id)


@callback
def _on_unsupported_protocol(
    hass: HomeAssistant,
    entry: QoffeeAutomatConfigEntry,
    err: UnsupportedProtocolError,
) -> None:
    """Show the protocol mismatch issue when a later connection attempt finds one.

    The probe of the setup covers an agent that is reachable then; this covers one
    that was off at that time (deferred setup) or got another version since.
    """
    async_create_protocol_mismatch_issue(
        hass, entry.entry_id, entry.title, err.agent_range
    )


@callback
def _on_connection(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry, connected: bool
) -> None:
    """Remove the issues that a working connection proves wrong."""
    if connected:
        async_delete_protocol_mismatch_issue(hass, entry.entry_id)
        async_delete_direct_link_denied_issue(hass, entry.entry_id)


@callback
def _ensure_device(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry, agent_id: str
) -> None:
    """Make sure the PC has a device before the manifest is known.

    The Wake-on-LAN button and the action ``run_command`` (``wake``) target the device
    of the PC; on a fresh registry nothing else creates it while the PC is off. The
    first manifest fills in the rest (version, link to the agent UI).
    """
    dr.async_get(hass).async_get_or_create(
        config_entry_id=entry.entry_id,
        identifiers={(DOMAIN, agent_id)},
        connections={
            (dr.CONNECTION_NETWORK_MAC, dr.format_mac(mac)) for mac in entry_macs(entry)
        },
        name=entry.title,
        manufacturer=MANUFACTURER,
        model=MODEL,
    )


async def _async_apps_option_updated(
    applied: bool, hass: HomeAssistant, entry: QoffeeAutomatConfigEntry
) -> None:
    """Reload the entry when the option for the app sub-device changed (T725).

    The device of the dedicated app switches is chosen when the switches are created,
    so a change needs a reload; any other update of the entry (the options of
    Wake-on-LAN, the boot id, the MAC addresses) leaves the entry as it is.
    """
    if bool(entry.options.get(CONF_APPS_SUB_DEVICE, False)) != applied:
        hass.config_entries.async_schedule_reload(entry.entry_id)


async def async_setup_entry(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry
) -> bool:
    """Set up QoffeeAutomat from a config entry."""
    entry.async_on_unload(
        entry.add_update_listener(
            partial(
                _async_apps_option_updated,
                bool(entry.options.get(CONF_APPS_SUB_DEVICE, False)),
            )
        )
    )
    if entry.data.get(CONF_HUB):
        return await async_setup_hub_entry(hass, entry, PLATFORMS)
    if entry.data.get(CONF_REVERSE):
        return await _async_setup_reverse_entry(hass, entry)
    integration = await async_get_integration(hass, DOMAIN)
    host: str = entry.data[CONF_HOST]
    port: int = entry.data[CONF_PORT]
    placeholders = {"host": host, "port": str(port)}
    client = QoffeeLinkClient(
        async_get_clientsession(hass),
        host,
        port,
        entry.data[CONF_TOKEN],
        entry.data[CONF_FINGERPRINT],
        client_name=hass.config.location_name,
        client_version=str(integration.version or "0"),
    )

    # Test the first connection before the setup goes on, so that a token, a protocol
    # version, a hub policy or a certificate that cannot work stops the setup. A PC that
    # is merely switched off does not: with a known agent id the entry loads without
    # the manifest (like a reverse entry), so Wake-on-LAN works before the PC was on.
    offline_agent_id: str | None = None
    try:
        await client.probe()
    except AuthenticationError as err:
        raise ConfigEntryAuthFailed(
            translation_domain=DOMAIN, translation_key="invalid_auth"
        ) from err
    except UnsupportedProtocolError as err:
        async_create_protocol_mismatch_issue(
            hass, entry.entry_id, entry.title, err.agent_range
        )
        raise ConfigEntryError(
            translation_domain=DOMAIN, translation_key="unsupported_protocol"
        ) from err
    except DirectLinkDeniedError as err:
        # The hub that manages the PC forbids direct links (D-029, S20).
        _on_direct_link_denied(hass, entry, True)
        raise ConfigEntryNotReady(
            translation_domain=DOMAIN,
            translation_key="direct_link_denied",
            translation_placeholders=placeholders,
        ) from err
    except CertificateMismatchError as err:
        # Reachable, but not with the pinned certificate: retrying is right, loading
        # an entry whose client can never connect is not.
        raise ConfigEntryNotReady(
            translation_domain=DOMAIN,
            translation_key="cannot_connect",
            translation_placeholders=placeholders,
        ) from err
    except CannotConnectError as err:
        if (offline_agent_id := entry.unique_id) is None:
            raise ConfigEntryNotReady(
                translation_domain=DOMAIN,
                translation_key="cannot_connect",
                translation_placeholders=placeholders,
            ) from err
        _LOGGER.debug("%s is not reachable, setting up without it: %s", host, err)
    except QoffeeLinkError as err:
        raise ConfigEntryNotReady(
            translation_domain=DOMAIN,
            translation_key="cannot_connect",
            translation_placeholders=placeholders,
        ) from err
    if offline_agent_id is None:
        # Offline, the issues stay until a connection proves them wrong.
        async_delete_protocol_mismatch_issue(hass, entry.entry_id)
        async_delete_direct_link_denied_issue(hass, entry.entry_id)

    manager = ManifestManager(hass, entry, client)
    connection = ConnectionState(
        client,
        entry.title,
        last_boot_id=entry.data.get(CONF_LAST_BOOT_ID),
        store_boot_id=partial(_store_boot_id, hass, entry),
        on_manifest_rev=manager.handle_hello_rev,
    )
    subscriptions = SubscriptionManager(hass, client, entry.title)
    # Callbacks run in reverse order: subscriptions, manifest, connection, client.
    entry.async_on_unload(client.stop)
    entry.async_on_unload(connection.close)
    entry.async_on_unload(manager.close)
    entry.async_on_unload(subscriptions.async_shutdown)
    entry.async_on_unload(
        client.add_direct_link_denied_listener(
            partial(_on_direct_link_denied, hass, entry)
        )
    )
    entry.async_on_unload(
        client.add_unsupported_protocol_listener(
            partial(_on_unsupported_protocol, hass, entry)
        )
    )
    entry.async_on_unload(
        client.add_connection_listener(partial(_on_connection, hass, entry))
    )

    if offline_agent_id is not None:
        return await _async_setup_offline_entry(
            hass, entry, offline_agent_id, client, manager, connection, subscriptions
        )

    client.start()
    try:
        await connection.async_wait_first_connection()
    except TimeoutError as err:
        raise ConfigEntryNotReady(
            translation_domain=DOMAIN,
            translation_key="cannot_connect",
            translation_placeholders=placeholders,
        ) from err
    if client.auth_failed:
        raise ConfigEntryAuthFailed(
            translation_domain=DOMAIN, translation_key="invalid_auth"
        )
    # The connection works: a hub that served the PC lets go of it, and the device and
    # the registry entries come over (before the manager registers the device).
    await async_adopt_agent(hass, entry)
    try:
        manifest = await manager.async_load()
    except (QoffeeLinkError, ProtocolError) as err:
        raise ConfigEntryNotReady(
            translation_domain=DOMAIN, translation_key="manifest_unavailable"
        ) from err

    entry.runtime_data = QoffeeAutomatRuntimeData(
        client=client,
        manifest_manager=manager,
        connection=connection,
        subscriptions=subscriptions,
        agent_id=manifest.agent.id,
        translation_keys=await async_load_translation_keys(hass),
        name=entry.title,
        macs=partial(entry_macs, entry),
        broadcast=partial(entry_broadcast, entry),
    )
    await hass.config_entries.async_forward_entry_setups(entry, PLATFORMS)

    # From now on a rejected token (revoked in the agent) starts reauthentication.
    entry.async_on_unload(
        client.add_auth_failed_listener(lambda _: entry.async_start_reauth(hass))
    )
    return True


async def _async_setup_offline_entry(
    hass: HomeAssistant,
    entry: QoffeeAutomatConfigEntry,
    agent_id: str,
    client: QoffeeLinkClient,
    manager: ManifestManager,
    connection: ConnectionState,
    subscriptions: SubscriptionManager,
) -> bool:
    """Finish the setup of a direct entry whose PC is switched off (deferred).

    The entry loads like a reverse entry: the entities that do not need the manifest
    (connectivity, power state, Wake-on-LAN) exist at once, and the first connection
    loads the manifest and lets the platforms add the rest, without a reload.
    """
    manager.start_following()
    # A hub that served the PC lets go of it; the registry entries come over.
    await async_adopt_agent(hass, entry)
    _ensure_device(hass, entry, agent_id)
    entry.runtime_data = QoffeeAutomatRuntimeData(
        client=client,
        manifest_manager=manager,
        connection=connection,
        subscriptions=subscriptions,
        agent_id=agent_id,
        translation_keys=await async_load_translation_keys(hass),
        name=entry.title,
        macs=partial(entry_macs, entry),
        broadcast=partial(entry_broadcast, entry),
    )
    # The first connection comes later, so a rejected token can only show up then.
    entry.async_on_unload(
        client.add_auth_failed_listener(lambda _: entry.async_start_reauth(hass))
    )
    client.start()
    await hass.config_entries.async_forward_entry_setups(entry, PLATFORMS)
    return True


async def _async_setup_reverse_entry(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry
) -> bool:
    """Set up an agent that dials Home Assistant (reverse link, D-043, ADR 0003).

    There is nothing to connect to and no reason to wait: the agent may be a laptop
    that is somewhere else. The entry loads at once with the entities that do not need
    the manifest; the first connection of the agent loads it and the platforms add the
    rest.
    """
    agent_id = entry.unique_id
    token_hash = entry.data.get(CONF_REVERSE_TOKEN_HASH)
    if agent_id is None or not token_hash:
        raise ConfigEntryError(
            translation_domain=DOMAIN, translation_key="reverse_entry_invalid"
        )
    if not async_ensure_view(hass):
        raise ConfigEntryNotReady(
            translation_domain=DOMAIN, translation_key="reverse_no_http"
        )
    integration = await async_get_integration(hass, DOMAIN)
    client = ReverseLinkClient(
        agent_id,
        client_name=hass.config.location_name,
        client_version=str(integration.version or "0"),
    )
    manager = ManifestManager(hass, entry, client)
    connection = ConnectionState(
        client,
        entry.title,
        last_boot_id=entry.data.get(CONF_LAST_BOOT_ID),
        store_boot_id=partial(_store_boot_id, hass, entry),
        on_manifest_rev=manager.handle_hello_rev,
    )
    subscriptions = SubscriptionManager(hass, client, entry.title)
    links = async_get_reverse_links(hass)
    links.know(entry.entry_id, token_hash)
    # Callbacks run in reverse order: subscriptions, manifest, connection, client,
    # and last the registration, so a connection that arrives meanwhile is refused.
    entry.async_on_unload(links.attach(entry.entry_id, client))
    entry.async_on_unload(client.stop)
    entry.async_on_unload(connection.close)
    entry.async_on_unload(manager.close)
    entry.async_on_unload(subscriptions.async_shutdown)

    manager.start_following()
    # A hub that served the PC lets go of it; the registry entries come over.
    await async_adopt_agent(hass, entry)
    entry.runtime_data = QoffeeAutomatRuntimeData(
        client=client,
        manifest_manager=manager,
        connection=connection,
        subscriptions=subscriptions,
        agent_id=agent_id,
        translation_keys=await async_load_translation_keys(hass),
        name=entry.title,
        macs=partial(entry_macs, entry),
        broadcast=partial(entry_broadcast, entry),
    )
    await hass.config_entries.async_forward_entry_setups(entry, PLATFORMS)
    return True


async def async_unload_entry(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry
) -> bool:
    """Unload a config entry; the callbacks registered on it stop the client."""
    return await hass.config_entries.async_unload_platforms(entry, PLATFORMS)


async def async_remove_entry(
    hass: HomeAssistant, entry: QoffeeAutomatConfigEntry
) -> None:
    """Remove the repair issues of a deleted config entry and forget its token."""
    async_delete_protocol_mismatch_issue(hass, entry.entry_id)
    async_delete_direct_link_denied_issue(hass, entry.entry_id)
    async_get_reverse_links(hass).forget(entry.entry_id)
    if entry.data.get(CONF_HUB):
        async_delete_direct_route_issues(hass, entry.entry_id)
    else:
        # A PC that had an entry of its own may belong to a hub now.
        for fleet in loaded_fleets(hass):
            fleet.async_schedule_resync(entry.entry_id)
