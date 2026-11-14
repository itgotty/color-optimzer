# Color Optimizer

**Saturation to 300%. Every Game. Free forever.**

Color Optimizer changes what your screen shows — it never touches the game. It is a free,
open-source alternative to PlexusX. No account, no card, no catch.

- Platform: Windows 10 / 11
- Tech: C# (.NET 8, WPF) + Windows Magnification API
- License: MIT (see `LICENSE`)

> **Important:** Color Optimizer is not a cheat. It draws a colour layer over the desktop
> using the built-in Windows Magnification API. It never reads or writes game
> memory, never injects, and never modifies game files.

## Download

Get the latest version from the **[Releases page](https://github.com/itgotty/color-optimzer/releases/latest)**
(`ColorOptimizer-v2.zip`).

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) if you do not have it.
2. Unzip the folder anywhere. The whole folder is the app.
3. Run `ColorOptimizer.exe`.

Games must run in **Borderless / Windowed Fullscreen**; Windows does not draw the
colour layer over exclusive fullscreen.

## Support

Color Optimizer is free. If it helps you, you can donate in the app under
**Settings → Donate** (BTC, ETH, LTC).

## Status

All twelve features are implemented and the project **compiles cleanly**
(0 warnings, 0 errors) with 194 automated checks passing and 2 skipped for
environmental reasons. Those checks cover the
colour maths, the gamma LUT, share codes, presets, the library, settings
persistence including legacy migration, and the live Magnification API. The app
opens and runs.

What is **not** verified is anything that needs a person at the screen: the
visual effect itself, resolution switching, crosshair click-through, dark boost
and phone control. Full results, including the exact commands and the one bug
found, are in **[docs/VERIFICATION.md](docs/VERIFICATION.md)**.

| Feature | Code | Compiles | Behaviour verified |
| --- | --- | --- | --- |
| 1. Saturation 100–300% (live, persisted) | ✅ | ✅ | partial |
| 2. Resolution / Refresh / HDR + stretched 4:3 | ✅ | ✅ | ❌ |
| 3. Digital Vibrance (NVAPI + AMD/Intel fallback) | ✅ | ✅ | ❌ |
| 4. Fine Tune (hue / contrast / gamma) | ✅ | ✅ | partial |
| 5. Per-game presets | ✅ | ✅ | ❌ |
| 6. Crosshair overlay | ✅ | ✅ | ❌ |
| 7. Library of looks | ✅ | ✅ | ✅ |
| 8. Share codes | ✅ | ✅ | ✅ |
| 9. Phone control | ✅ | ✅ | partial |
| 10. Dark Boost | ✅ | ✅ | partial |
| 11. UI/UX basics | ✅ | ✅ | ❌ |
| 12. Trust (SHA-256, VirusTotal & GitHub links) | ✅ | ✅ | ✅ |

## Build

Requirements: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet build src/Whiter/Whiter.csproj -c Release
```

The executable is produced at `src/Whiter/bin/Release/net8.0-windows/ColorOptimizer.exe`.
Details, publishing and troubleshooting: **[BUILD.md](BUILD.md)**.
CI (`.github/workflows/build.yml`) builds, publishes, hashes and attaches the
binary to a GitHub Release on any `v*` tag.

Working notes and per-feature state: **[docs/STATUS.md](docs/STATUS.md)**.

## Portable mode

Settings live in `%APPDATA%\ColorOptimizer` by default. Two ways to move them:

- **Portable install:** put a `portable.txt` next to `ColorOptimizer.exe`. An empty file
  means "use a `data` folder beside the exe"; a file containing a path uses that
  path.
- **Ad-hoc override:** set the `WHITER_DATA_DIR` environment variable.

Both relocate `settings.json`, `library.json` and `error.log` together, which is
also how the integration script runs the app without touching the real profile.

## Tests

```powershell
dotnet run --project tests/Whiter.SmokeTests -c Release          # 194 logic + API checks
powershell -NoProfile -ExecutionPolicy Bypass -File tests/integration.ps1   # 14 end-to-end checks
```

The integration script launches the real executable and verifies the crosshair
window, the phone listener and preset activation by a real process.

## How it works

1. **Magnification API** — `MagInitialize()` + `MagSetFullscreenColorEffect()`
   with a 5×5 colour matrix applies a linear transform (saturation, vibrance,
   hue, contrast) to everything on screen. This is a documented Windows feature.
2. **Gamma LUT** — hue/contrast are linear, gamma is not, so gamma and the
   Dark Boost gain go through `SetDeviceGammaRamp` instead. The original ramps
   are captured at start-up and restored on exit.
3. **No game interaction** — Color Optimizer never opens the game, never reads or writes
   its memory and never modifies game files.
4. **No network** — no telemetry, no update pings. The only optional listener is
   the LAN phone-control server, and it is off by default.

## What Color Optimizer cannot do

Stated plainly, because a trust-first product cannot afford to over-promise:

- **Exclusive fullscreen is not covered.** Windows does not draw the
  magnification layer there. Use Borderless / Windowed Fullscreen.
- **One saturation for all monitors.** The API is fullscreen-wide, not per-display.
- **No in-game filters.** There is no wallhack-style enemy highlighting, and
  there never will be — that would require reading game memory.
- **Custom resolutions need NVIDIA.** AMD/Intel users get the standard modes only.
- **Windows only.**
- **Clipping at high saturation.** A 5×5 matrix is linear; pure red at 300% will
  clip toward white. This is physics, not a bug we can tune away.

## Project layout

```
src/Whiter/
├── Native/        P/Invoke: Magnification, DisplaySettings, DisplayConfig (HDR), NVAPI, gdi32
├── Services/      ColorEffectEngine, GammaRampService, SettingsService, GpuDetector, ...
├── Models/        AppSettings, LookPreset, BuiltInPresets, sub-settings
├── Views/         WelcomeWindow (first-run wizard)
├── Themes/        Styles.xaml (dark theme)
└── MainWindow.xaml(.cs)
```

Settings are stored as JSON in `%APPDATA%\ColorOptimizer\settings.json`; crashes are
logged to `%APPDATA%\ColorOptimizer\error.log` (never shown as a dialog, so a game is
never interrupted).

## Trust

- The About tab shows a **display self-test** that measures whether the colour layer actually reaches the screen, instead of asking you to believe it does.
- VirusTotal is one click away — the app never uploads anything itself.
- The build number is shown in the sidebar (`v1.x.0 · Build N`) and matches the folder in `build\`.
- No telemetry, no network connections, no background service.

> The SHA-256 panel and the GitHub link were removed from the About tab at the
> product owner's request.