# Game Tuner

A small Windows 11 app (C# / WPF) that applies a color preset while a chosen game is in the foreground, then restores the original display values. It was built for personal use with ROB RUN. The user interface is in Italian.

![Game Tuner main window](docs/screenshot.png)

## What it does

- Adjusts saturation, brightness, contrast, gamma and warmth.
- Shows a before/after preview with a draggable divider, using a scene drawn by the app.
- Saves presets as JSON, asks before discarding unsaved changes and keeps a protected neutral preset.
- Toggles with a global hotkey (default Ctrl+Alt+F10).
- Lets you type the game process name or pick it from the open apps.
- Restores the original colors on alt-tab, when the game or the app closes, and on the next launch after a crash.
- Offers a 10-second test on the real screen.
- Refuses to apply colors while Crosshair Patch is running.

It does not read or modify the game's files or memory, inject code, install hooks or simulate input. While running, it only checks which window is in the foreground and the system process list (process names and IDs). The list of open windows and their titles is read only when you press "Scegli tra le app aperte" (pick from the open apps), and the titles are never saved.

## Technical notes

- **Saturation:** NVIDIA Digital Vibrance through undocumented NVAPI functions. If a call fails, saturation is reported as unavailable and the other controls keep working.
- **Brightness, contrast, gamma, warmth:** combined into one curve and set with `SetDeviceGammaRamp`. Each write is read back to confirm it.
- **Crash recovery:** the original values are written to disk before the first change. A pending backup is restored first, is never overwritten with current values, and is deleted only after the restore has been verified.
- **Self-test:** `--selftest` checks backup, restore, blocking, curve, preset, preview and input logic against a simulated display, without touching the real one.

## Build

Requires Windows 11 and the .NET 10 SDK (x64). There are no NuGet dependencies.

```powershell
dotnet build
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
.\publish\GameTuner.exe --selftest | Out-Host
```

The published executable needs the .NET 10 Desktop Runtime.

## Known limits

- **Anti-cheat compatibility is not confirmed.** Kefir's help center does not mention color settings, but it warns that overlays giving an unfair advantage can lead to a ban. I found no official statement from Easy Anti-Cheat about tools like this. Use it at your own risk.
- A driver update may break the undocumented NVAPI calls.
- If the app is force-closed, colors stay changed until it is opened again.
- Windows rejects very extreme curves; the app shows a warning when that happens.
- With HDR on, only saturation is applied.
- The preview is approximate: the saturation effect is an estimate and may differ from the driver.
- Unsaved preset changes are lost if Windows shuts down, because restoring the colors comes first.
- Microsoft Store apps may all appear as `ApplicationFrameHost` in the app picker.
- Night light can interfere with warmth and gamma, and the app cannot detect it reliably.
- Behavior in exclusive fullscreen has not been verified.
- Tested on one PC only (RTX 3060, one SDR monitor).

## Restoring colors manually

1. Reopen Game Tuner: it restores any pending backup by itself.
2. If it does not start, open NVIDIA Control Panel > Display > Adjust desktop color settings. Set digital vibrance to 50% and the other values to default.
3. If the curve is still wrong, restart the PC, which normally resets it.

Do not delete `%LOCALAPPDATA%\GameTuner\ripristino.json`: it holds the original values.

## Credits and disclaimer

- [NvAPIWrapper](https://github.com/falahati/NvAPIWrapper) was consulted for the Digital Vibrance function IDs and struct layout. No code was copied from it.
- Developed with the help of [Claude Code](https://claude.com/claude-code).
- Not affiliated with or endorsed by Kefir or NVIDIA. Names and trademarks belong to their owners.

## License

[MIT](LICENSE)
