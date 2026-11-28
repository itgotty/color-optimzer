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

**[Download ColorOptimizer.exe](https://github.com/itgotty/color-optimzer/releases/latest/download/ColorOptimizer.exe)**
(about 63 MB, Windows 10 / 11, 64-bit)

One file. Nothing to install, no .NET needed.

## Quick start

1. Run `ColorOptimizer.exe`. The build is unsigned, so Windows may show
   "unknown publisher": choose **More info → Run anyway** if you trust the source.
   You can compare the SHA-256 with the one on the release page first.
2. On the **Color** tab, move **Saturation** until you like the picture.
3. Start your game in **Borderless / Windowed Fullscreen**. Windows does not draw
   the colour layer over exclusive fullscreen.
4. Optional: in **Library**, select a game and save the current look for it.

Only one copy runs at a time; starting it again brings the open window to the front.

## Screenshots

![Color tab with the Saturation and Digital Vibrance sliders](docs/images/color.png)

![Crosshair tab with style, size, opacity and colour settings](docs/images/crosshair.png)

![Dark Boost tab with its ban-risk warning, sliders and hold key](docs/images/dark-boost.png)

## Support

Color Optimizer is free. If it helps you, you can donate in the app under
**Settings → Donate** (BTC, ETH, LTC).

## Status

All eleven features are implemented and the project **compiles cleanly**
(0 errors) with over 200 automated checks. Those checks cover the
colour maths, the gamma LUT, share codes, presets, the library, settings
persistence including legacy migration, and the live Magnification API.

All features are marked as tested except **Dark Boost**, which is still being
tuned. Details of the automated results are in
**[docs/VERIFICATION.md](docs/VERIFICATION.md)**.

| Feature | Code | Compiles | Tested |
| --- | --- | --- | --- |
| 1. Saturation 100–300% (live, persisted) | ✅ | ✅ | ✅ |
| 2. Resolution / Refresh / HDR + stretched 4:3 | ✅ | ✅ | ✅ |
| 3. Digital Vibrance (NVAPI + AMD/Intel fallback) | ✅ | ✅ | ✅ |
| 4. Fine Tune (hue / contrast / gamma) | ✅ | ✅ | ✅ |
| 5. Per-game presets | ✅ | ✅ | ✅ |
| 6. Crosshair overlay | ✅ | ✅ | ✅ |
| 7. Library of looks | ✅ | ✅ | ✅ |
| 8. Share codes | ✅ | ✅ | ✅ |
| 9. Dark Boost | ✅ | ✅ | ❌ |
| 10. UI/UX basics | ✅ | ✅ | ✅ |
| 11. Trust (SHA-256, VirusTotal link) | ✅ | ✅ | ✅ |

## Build

Requirements: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet build src/ColorOptimizer/ColorOptimizer.csproj -c Release
```

The executable is produced at `src/ColorOptimizer/bin/Release/net8.0-windows/ColorOptimizer.exe`.
`tools/new-build.ps1` creates the self-contained single-file version used for releases.
Details, publishing and troubleshooting: **[BUILD.md](BUILD.md)**.
CI (`.github/workflows/build.yml`) builds and publishes every push and keeps the
result as a workflow artifact.

Working notes and per-feature state: **[docs/STATUS.md](docs/STATUS.md)**.

## Portable mode

Settings live in `%APPDATA%\ColorOptimizer` by default. Two ways to move them:

- **Portable install:** put a `portable.txt` next to `ColorOptimizer.exe`. An empty file
  means "use a `data` folder beside the exe"; a file containing a path uses that
  path.
- **Ad-hoc override:** set the `COLOROPTIMIZER_DATA_DIR` environment variable.

Both relocate `settings.json`, `library.json` and `error.log` together, which is
also how the integration script runs the app without touching the real profile.

## Tests

```powershell
dotnet run --project tests/ColorOptimizer.SmokeTests -c Release          # logic + API checks
powershell -NoProfile -ExecutionPolicy Bypass -File tests/integration.ps1   # 14 end-to-end checks
```

The integration script launches the real executable and verifies the crosshair
window and preset activation by a real process.

## How it works

1. **Magnification API** — `MagInitialize()` + `MagSetFullscreenColorEffect()`
   with a 5×5 colour matrix applies a linear transform (saturation, vibrance,
   hue, contrast) to everything on screen. This is a documented Windows feature.
2. **Gamma LUT** — hue/contrast are linear, gamma is not, so gamma and the
   Dark Boost gain go through `SetDeviceGammaRamp` instead. The original ramps
   are captured at start-up and restored on exit.
3. **No game interaction** — Color Optimizer never opens the game, never reads or writes
   its memory and never modifies game files.
4. **No network** — no telemetry, no update pings, no listeners.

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
src/ColorOptimizer/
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
