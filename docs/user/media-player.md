# The PC as a media player

The integration adds a **Media player** entity to the device of the PC. It shows what plays on the PC (title, artist, album, the
program, length and position) and controls it: play, pause, stop, next, previous, volume and mute. It works with every program
that shows up in the Windows volume flyout, such as Spotify, a browser, VLC or the Windows media player.

The entity exists only while the agent **announces the feature `media`** (a Windows agent does). Without the feature there is no
media player entity at all.

## What it shows

| Attribute | Comes from |
|-----------|------------|
| State `playing`, `paused`, `idle` | Metric `media.state` |
| Title, artist, album | Metrics `media.title`, `media.artist`, `media.album` |
| Program | Metric `media.app` (for example *Spotify*) |
| Length, position | Metrics `media.duration`, `media.position` |
| Volume, mute | Metrics `audio.volume`, `audio.muted` |
| Whether *next* and *previous* are offered | Metrics `media.can_next`, `media.can_previous` |

* The player is **idle** when no program offers a media session, or when it neither plays nor is paused. It then shows no title.
* The player is **unavailable** while the agent is not connected and **while nobody is logged in**: the media session belongs to
  the user, so without a user session there is nothing to show or control.
* With several programs that play, Windows decides which is the *current* session (usually the one that started last). The
  player follows that one.
* The position is sent **only when something changes** (another track, play or pause, or a jump in the track), together with
  the time at which it was valid; Home Assistant counts on from there. This keeps the traffic low. A PC whose clock is off still
  shows the right position, because the position is related to the time of the message that carried it.
* **Cover art is not supported.** The agent does not publish it, so the entity has no picture. This is a known limitation.
* The buttons *next* and *previous* follow what the program offers **right now** (`media.can_next`, `media.can_previous`). A
  browser tab, for example, offers them only while its page has a playlist; while it says no, Home Assistant hides the button
  and refuses the action. An agent that does not report these metrics (an older version, or Linux) keeps both buttons.

## The metrics are separate entities

The `media.*` metrics also exist as **sensors, all disabled by default**. Enable the ones you want to use in automations
(*Media title*, *Media state*, ...). The media player entity does **not** depend on them: it subscribes to the metrics itself,
and only while the media player entity is enabled. A PC whose media player is disabled in the entity registry costs nothing:
the agent does not even look at the media session.

## Controls

| Action of Home Assistant | What the agent does |
|--------------------------|---------------------|
| `media_player.media_play`, `media_pause`, `media_play_pause`, `media_stop` | Sends the request to the current media session (the built-in action `media.control`). |
| `media_player.media_next_track`, `media_previous_track` | The same. |
| `media_player.volume_set`, `volume_up`, `volume_down` | Sets the master volume (the audio action, `Level` 0 to 100). |
| `media_player.volume_mute` | Mutes or unmutes the sound (the audio action). |

`media.control` is also a [built-in action](reference/actions.md) that you can use in your own commands, with the choice
*Action* (`play`, `pause`, `play_pause`, `next`, `previous`, `stop`). The agent asks Windows for the current session at the
moment of the request. A few details:

* **Without any media session** (a classic player that does not register with Windows) the agent **presses the media key**
  instead (what `media.key` does). The same happens when the request could not be delivered because the session closed at that
  moment.
* **A session that refuses** the request makes the run **fail** with a message such as *The media session of Chrome refused the
  request next*. No media key is pressed: it would reach the same program, or another one that you did not mean. The run is not
  reported as a success when nothing happened.
* `play` on a track that plays and `pause` on one that does not succeed and change nothing, so repeating a request is safe.
* The media keys only know a toggle. Without any session `pause` therefore presses nothing: a toggle could *start* music.
* A media key that Windows does not accept (on the lock screen, or while a program with administrator rights has the focus) makes
  the run fail with the error code of Windows.
* A control **does not wait** for the effect. The state follows from the metrics, which the agent samples every two seconds while
  the media player is enabled, so a pause shows up in Home Assistant a moment later. A run that the agent accepted and that fails
  afterwards (for example a refused *next*) is written to the Home Assistant log as a warning, and its event `command_finished`
  carries the exit code.
* Turning the PC on or off is not a feature of the media player; use the Wake-on-LAN button and the power commands.

### Browsers

Chrome, Edge and Firefox register every tab that plays media with Windows. What such a session offers depends on the page:

* **Play and pause** work for nearly every page.
* **Next and previous** work only when the page handles them (it registers the media session actions `nexttrack` and
  `previoustrack`). YouTube does in a playlist, many video pages do not. The buttons in Home Assistant follow that.
* Title and artist come from the page as well; many pages do not provide them.

### Master volume, not the volume of a tab

Volume and mute are the **master volume of the default playback device**, the device that the Windows Sound settings show as the
default (the sensor *Audio output device*). They are not the volume of a single program or browser tab: the volume slider of a
YouTube player, or the per-program volume of the Windows volume mixer, is not changed. When a program is quiet although the
master volume is up, check its own volume and the volume mixer.

### Mute

The mute control of the PC is the switch **Mute** (earlier versions called it *Mute or unmute*): on means the sound is muted.
Renaming it changed nothing else; its entity id, your automations and dashboards stay as they are. If you want a button that
switches between muted and not muted, create a command with the built-in action `audio.toggle_mute`, which needs no variable.

```yaml
# Pause the music when the doorbell rings
actions:
  - action: media_player.media_pause
    target:
      entity_id: media_player.gaming_pc_media_player
```

## Troubleshooting

| Symptom | Check |
|---------|-------|
| There is no media player entity | The agent has to announce the feature `media`. Check the agent version and reload the integration entry. |
| The player is unavailable | The PC is off or nobody is logged in. Wait for the event `session_ready`. |
| The player stays *idle* although music plays | The program does not register with the Windows media transport controls. If it does not show in the volume flyout (the one that opens with the volume keys), it is not visible to the agent either. |
| A control does nothing | Look at the Home Assistant log, at the log of the session helper on the PC (`%LOCALAPPDATA%\QoffeeAutomat\logs\sessionhost.log`, which names the program that got the request and what it offered) and at the *Events* of the device for `command_finished`. A program that refuses the request makes the run fail; the media key is used only when there is no session. |
| *Next* or *previous* is missing | The program does not offer it at the moment (`media.can_next`, `media.can_previous`), for example a browser tab without a playlist. |
| Volume or mute fails | The run says why: no default playback device, or the Windows audio service is not running. The session helper log has the error code of Windows (for example `0x80070490`). |
| The volume changes, but a program stays quiet | The media player sets the master volume of the default playback device, not the volume of a program or tab. Check the volume mixer of Windows and the player itself. |
| The title is missing for a browser tab | The page has to provide its metadata to Windows; many do not. |
