# Updates

The agent tells Home Assistant when a newer release exists, and Home Assistant can install it on the PC. This page says what the
agent contacts, what it checks before it installs, and how to switch the check off.

## What you see in Home Assistant

The device of the PC gets an **Agent** entity of the type *update* (the *update* platform). It shows the installed version, the
newest release, a one-line summary and a link to the release page. **Release notes** in its dialog shows the full notes of the
release. **Install** installs the newest release on the PC.

* The entity exists while the agent announces the feature `update`. That is the case for the Windows agent; the Linux agent
  and older agents do not have it.
* The state is **unknown** while the agent does not know the newest release: the check is switched off, has not run yet (it
  runs two minutes after the agent started) or failed. The entity never claims *up to date* without having checked.
* While **Install** runs, Home Assistant shows the update as in progress. The agent downloads the installer before it answers,
  which can take a few minutes. The entity then becomes unavailable while the agent restarts, and shows the new version when it
  is connected again.
* The four metrics behind it, `agent.version`, `agent.latest_version`, `agent.release_url` and `agent.release_notes`, are also
  sensors of the device. They are **disabled** by default; the update entity follows them by itself.

An automation can start the same installation:

```yaml
actions:
  - action: update.install
    target:
      entity_id: update.gaming_pc_agent
```

## The update check

Once a day the agent asks the GitHub releases page of the project for the newest release:

```
GET https://api.github.com/repos/<owner>/<project>/releases/latest
```

* It is **the only request the agent makes to the internet on its own**. It sends no cookie, no token and no identifier of the
  PC; the request carries `User-Agent: QoffeeAutomat/<version>`, as GitHub requires. GitHub sees the public address of your
  network and the agent version, like for any download.
* The first check runs two minutes after the agent started, then every 24 hours. A failed check (no network) is logged and tried
  again at the next interval.
* Drafts, pre-releases and tags that are not a version number are never offered.
* Nothing is downloaded by the check. It only reads the version, the release page and the release notes.

### Switch the check off or check manually

In the web interface open **Settings** → **Updates**:

* **Check for a new release once a day** switches the automatic check on or off.
* **Also check on startup** (available while the automatic check is on) runs an additional check shortly after the agent starts.
* **Install updates automatically** (available while the automatic check is on, off by default) installs a newer release as soon
  as the check finds one, without a click. The agent never interrupts a running command for this: while a command is running
  the installation waits and is tried again a minute later. The installation is the same one as **Install** below, with the same
  checksum and signature checks. The agent restarts briefly while the installer replaces its files.
* **Check for updates** checks GitHub immediately on demand, even when automatic checks are switched off.
* **Install now** appears next to it while a newer release is known and installs it right away.

You can also configure this in `settings.json` (or through `PUT /api/v1/settings`):

```json
{
  "updates": { "check": false, "checkOnStart": true, "intervalHours": 24, "autoInstall": false }
}
```

| Member | Meaning |
|--------|---------|
| `check` | `false` switches automatic checks off. Absent or `true`: on. |
| `checkOnStart` | `false` skips the check on startup (waits one full interval instead). Only applies while `check` is on. Absent or `true`: on. |
| `intervalHours` | Hours between two checks, 1 to 720. Absent: 24. |
| `autoInstall` | `true` installs a newer release automatically once no command is running. Only applies while `check` is on. Absent or `false`: off. |

With automatic checks off the agent makes **no request on its own** and reports no newest version until you click **Check for updates** or run **Install**. The setting takes effect within a few minutes without a restart.

## Where you can install an update

When a newer release is known, you can start the installation from several places; all of them run the same steps described
below:

* **Dashboard**: a card at the top shows the installed and the new version, a link to the release notes and the button
  **Download & install now**.
* **Settings** → **Updates**: the button **Install now**.
* **Windows tray icon**: the icon gets a small blue dot, the tooltip adds *update vX.Y.Z available*, and the menu offers
  **Check for updates** and **Install update vX.Y.Z**. Only an administrator in the console session can install from the tray;
  the agent checks this itself and refuses anybody else. **Check for updates** is open to every user of the console session.
* **Home Assistant**: the update entity of the PC.
* The API: `POST /api/v1/updates/install`.

## What happens on Install

The action `agent.update` (the command `agent_update`) runs as the system, because the installer needs administrator rights. It
takes no parameters, so nothing that Home Assistant sends can change what runs. In this order:

1. It asks GitHub for the newest release and stops with *already at the newest release* when the agent is not older.
2. It downloads `SHA256SUMS.txt` and the installer of this PC's architecture (`QoffeeAutomat-Setup-<version>-x64.exe` or
   `-arm64.exe`) from `github.com` or `githubusercontent.com` over HTTPS (also after redirects), with a size limit and a time
   limit, into a new folder below `%ProgramData%\QoffeeAutomat\data\updates` that only the system and administrators can write to.
3. It compares the **SHA-256 checksum** of the installer with its line in `SHA256SUMS.txt`. A different checksum, a missing line
   or a missing checksum file **refuses the installer**: it is deleted and nothing is started.
4. When the **running** agent is signed, the installer must carry a trusted **Authenticode signature** too, otherwise it is
   refused and deleted. An unsigned build (a development build, a portable archive) compares the checksum only.
5. It tells every connected client `bye` with the reason `update`.
6. It starts the installer silently (`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`, log in `%ProgramData%\QoffeeAutomat\logs\update-installer.log`)
   and does not wait for it. The installer stops the service, replaces the files and starts it again; Home Assistant reconnects.

A refusal is shown in Home Assistant as an error with the reason, for example *The checksum of QoffeeAutomat-Setup-1.2.0-x64.exe
does not match SHA256SUMS.txt; the installer is refused and deleted.* The agent keeps running as it was.

!!! warning "What the checksum does and does not protect"
    `SHA256SUMS.txt` comes from the same release as the installer. It detects a damaged or swapped download, but it cannot detect
    a release that was manipulated as a whole. The signature can, and it is checked while the running build is signed. Releases
    are immutable and built by a public workflow; see [Verify your download](verify-download.md) to check one by hand. If you do
    not want a PC to install anything from the internet, switch the check off and update by hand.

## Updating by hand

Download the installer from the release page, [verify it](verify-download.md) and run it. The agent keeps its configuration. The
integration in Home Assistant is updated through HACS; update the agent and the integration to the same version.

## Troubleshooting

| Symptom | Cause and remedy |
|---------|------------------|
| The update entity is *unknown* | The check is off, the agent started less than two minutes ago, or the PC cannot reach `api.github.com`. See the agent log (`Update check ...`). |
| No update entity at all | The agent does not announce the feature `update` (not a Windows agent, or an agent older than this feature). |
| *The installer is refused* | The message names the check that failed. Do not install by hand until you know why; [verify the download](verify-download.md). |
| *The release has no installer for arm64* | The release has no installer for this PC's architecture. |
| The agent does not come back | See `%ProgramData%\QoffeeAutomat\logs\update-installer.log` and start the service from the Services app. Read the log only from an elevated command prompt or PowerShell (for example `Get-Content "$env:ProgramData\QoffeeAutomat\logs\update-installer.log"`), not in Windows Explorer: clicking *Continue* there changes the folder permissions. If the permissions were changed or the service refuses to start because of them, run `qoffeeautomat service repair` (`QoffeeAutomat.Agent.exe service repair` in the installation folder) from an elevated prompt and start the service again. |
