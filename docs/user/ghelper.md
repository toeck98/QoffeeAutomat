# G-Helper profiles (ASUS laptops)

[G-Helper](https://github.com/seerge/g-helper) is a small tool that controls the performance modes, the graphics card, the battery
charge limit, the fans and the keyboard light of ASUS laptops. When the agent finds G-Helper on the PC, its web interface gets the
page **G-Helper**. There you save sets of settings as **profiles** and apply them from the page, from Home Assistant, from
commands and from modes.

G-Helper is not part of QoffeeAutomat. The agent neither installs nor updates it.

## When the page appears

The agent looks for a running G-Helper and for its startup task (*Run on Startup* in G-Helper). This happens in the session of the
logged-in user, so somebody has to be logged in. If you start G-Helper only by hand, enter the path of `GHelper.exe` on the page
**Settings** under *G-Helper*; the menu entry then always appears. A path must name a file on a local drive.

## Create a profile

1. Set up G-Helper the way you want it.
2. Open **G-Helper** in the web interface, choose **New profile** and then **Take over current G-Helper configuration**.
3. Clear everything that the profile should not touch. **An empty field leaves the setting as it is.**
4. Give the profile an id and a name and save it.

| Field | Meaning |
|-------|---------|
| Performance mode | Balanced, Turbo, Silent, or a custom mode of G-Helper that you took over. It is set for mains power and for battery. |
| GPU mode | Eco, Standard or Optimized. *Ultimate* is not offered, because it needs a reboot. |
| Charge limit | 40 to 100 percent. Some models only know 60, 80 and 100. |
| Refresh rate | A fixed rate in hertz, or `0` for the automatic mode of G-Helper. |
| Power limits | In watts, for the performance mode of the profile. G-Helper applies them only within the range of your model. |
| Keyboard light | Brightness, mode, colour and speed. |
| Further settings | Any other keys of the configuration file of G-Helper as JSON, for example fan curves. `null` removes a key. |

## How a profile is applied

* **Restart G-Helper** (the default) works for every setting. The agent asks G-Helper to end, merges the settings of the profile into its
  configuration file and starts it again. All other settings stay as they are, and the previous file is kept next to it as a backup. This takes a few seconds.
* **Live** changes the firmware directly, without a restart. It works only for the performance mode (Balanced, Turbo, Silent) and the
  charge limit. The window of G-Helper does not show the change, its fan curves and power limits are not applied, and G-Helper sets its own
  values again when it restarts or when you change the mode there. If the laptop has no such interface, the agent restarts G-Helper
  instead, unless you switch that off in the profile; then you get an error.

Restarting needs a logged-in user. Without one, the profile fails with `no_session`.

## In Home Assistant

All enabled profiles with *Expose in Home Assistant* are the options of one **select** entity (`agent_ghelper_profile`). It shows the active
profile, or *custom* when the settings of G-Helper match none. In an automation:

```yaml
actions:
  - action: qoffeeautomat.run_command
    target:
      device_id: 0123456789abcdef0123456789abcdef
    data:
      command: agent_ghelper_profile
      variables:
        Profile: quiet
```

In your own commands use the [built-in action](reference/actions.md#g-helper) `ghelper.apply_profile`; the steps of a mode can use the command
`agent_ghelper_profile`.

## Troubleshooting

* **The menu has no entry G-Helper.** G-Helper does not run and has no startup task, or nobody is logged in. Start G-Helper and open another
  page of the web interface, or set the path on the page *Settings*.
* **"The configuration was written and G-Helper was restarted without its startup task".** G-Helper now has only the rights of the user. If you
  need its functions that require an administrator, switch on *Run on Startup* in G-Helper.
* **The profile was applied but Home Assistant shows *custom*.** G-Helper changed a value that the profile names, for example because the model does not
  support it. Take over the current configuration and compare.
