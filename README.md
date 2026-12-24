# LightBar

Control the **ROG Aura Monitor Light Bar** (ALB01, USB `0B05:1AC8`) without DisplayWidget Center or Armoury Crate.

- a window with brightness, colour temperature, RGB effects and presets;
- a tray icon (optional);
- smooth fade on power on, power off and preset changes;
- the lamp turns off when the PC is locked or goes to sleep, and turns back on afterwards (can be disabled in settings);
- the lamp turns off when Windows starts shutting down or restarting, and its light comes back on the next start (can be disabled);
- several lamps at once: all together, or one chosen in the window, tray, API or command line;
- starts with Windows (on by default, can be disabled);
- command line: `lightbar.ps1`;
- a local HTTP API protected by access keys;
- English or Russian interface: Settings → Language (Same as Windows, Русский, English), switches at once.

## Quick start

```powershell
.\build.ps1        # build LightBar.exe; needs only .NET Framework 4, which ships with Windows
.\LightBar.exe     # open the window; with /tray it starts in the tray
```

LightBar talks to the lamp directly over USB HID. No ASUS software or DLLs are required.

```powershell
.\lightbar.ps1 status
.\lightbar.ps1 preset Night  # preset name as stored in settings.json (Ночь if it was created in Russian)
```

```powershell
$h = @{ Authorization = "Bearer $env:LIGHTBAR_KEY" }
Invoke-RestMethod http://127.0.0.1:47370/api/toggle -Method Post -Headers $h
```

## Documentation

The documentation is in Russian. Start with the [table of contents](docs/README.md). It lives in `docs/` and can be published to the repository wiki with `.\tools\wiki.ps1 publish` (see [code structure](docs/architecture.md#документация-и-вики)).

| | |
|---|---|
| [User guide](docs/user-guide.md) | window, tray, presets, several lamps, automation, several Windows users, settings, `settings.json`, troubleshooting, removing the lamp from "Safely Remove Hardware" |
| [HTTP API](docs/api.md) | keys, security, all commands, several lamps, errors, examples for PowerShell, curl, AutoHotkey, Python |
| [Command line](docs/cli.md) | `lightbar.ps1` |
| [Lamp and protocol](docs/device.md) | USB HID protocol, white formula, RGB quirks, measurements |
| [Code structure and build](docs/architecture.md) | files, layers, threads, build, C# 5 limitations |
| [Checks and releases](releases/README.md) | `tools/test.ps1`, GitHub Actions, release packages and rules |

## Checks and releases

`.\tools\test.ps1` runs the offline checks. They need no lamp and cover the build, scripts, the white formula, settings migration, API keys and docs. GitHub Actions runs the same checks on every push. Pushing a `vX.Y.Z` tag that matches `VERSION` builds `LightBar-X.Y.Z-win.zip` and publishes it in Releases.

## License

[BSD 3-Clause](LICENSE). ASUS, ROG and Aura are trademarks of ASUSTeK Computer Inc.; this project is not affiliated with or endorsed by ASUS.
