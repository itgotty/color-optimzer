# Phase 1 — Acceptance Status

Legend: **Implemented** = code written. **Verified** = compiled and exercised.

The project now compiles cleanly and 97 automated checks pass, including the
live Magnification API on real hardware. Measured results are in
[VERIFICATION.md](VERIFICATION.md); this file tracks the *interactive* criteria
that still need a person at the screen, and those are marked ❌ / partial below.

Nothing here is "Verified" purely because the code exists.

## Feature 1 — Saturation slider (100–300%)

| Criterion | Status | Notes |
| --- | --- | --- |
| Slider 100–300 changes colour live | Implemented | `MagSetFullscreenColorEffect` re-applied on every `ValueChanged`; API call itself verified live |
| 100 = no change | ✅ Verified (numeric) | Test asserts the neutral matrix equals the identity element-wise; the API accepted it |
| 300 = clearly triple saturation | Implemented | Rec.709-luminance-preserving matrix; grey-in/grey-out and spread-increase proven by test |
| Value survives restart | ✅ Verified | Write/read round-trip, debounce and flush all exercised; Phase 1 file format still loads |
| Works in borderless fullscreen | Implemented | That is the case the Magnification API does cover |
| No flicker while dragging | Implemented | One matrix write per change, no window/render churn, no file write per tick — perceptual, needs eyes |
| Exit restores original colour | ✅ Verified (API level) | `Dispose()` writes identity and restores gamma ramps; test confirms no throw, visual restore not observed |

**Known limitation (honest):** a linear matrix cannot avoid clipping at 300%.
Highly saturated colours (pure red, pure blue) will clip toward white. This is
inherent to a 5x5 matrix and is documented rather than hidden.

## Feature 2 — Resolution tab

| Criterion | Status | Notes |
| --- | --- | --- |
| Resolution list from `EnumDisplaySettings` | Implemented | Deduplicated, sorted, defensive iteration cap |
| Refresh rate list per resolution | Implemented | |
| HDR toggle only when supported | Implemented | `DisplayConfigGetDeviceInfo`, toggle hidden when `AdvancedColorSupported` is false |
| Stretched 4:3 presets | Implemented | `DMDFO_STRETCH` via `DM_DISPLAYFIXEDOUTPUT` |
| Rollback on failure | Implemented | Current mode captured before apply, restored on failure |
| "Requires NVIDIA" message for custom resolutions | Implemented | Custom resolutions are not implemented at all; the note says so |

**Fixed in this phase:** the original `Apply()` built a *blank* DEVMODE, so the
driver received width/height/Hz with every other field zeroed. It now starts
from the live mode and validates with a `CDS_TEST` pass before switching, which
removes the "screen goes black, mode rejected" path.

## Feature 11 — UI/UX behaviour

| Criterion | Status | Notes |
| --- | --- | --- |
| Fullscreen game does not turn colour off | Implemented | Detection only changes the hint text |
| Update downloads pause in fullscreen | Not implemented | There is no updater yet; the gate (`FullscreenDetector.ShouldStayQuiet`) exists for it to use |
| Window fits a 600 px tall screen | Implemented | Height clamped to work area, never below `MinHeight` |
| Animated background slows after inactivity | N/A | There is no animated background; nothing to slow |
| No error box over a fullscreen game | Implemented | Status text only; unhandled exceptions are logged to `%APPDATA%\ColorOptimizer\error.log` and swallowed |
| First-run wizard appears once | Implemented | `FirstRunCompleted` persisted |
| Tray icon with Show/Enable/Quit | Implemented | Now uses the real `whiter.ico` instead of the generic system icon |

## Feature 12 — Trust

| Criterion | Status | Notes |
| --- | --- | --- |
| SHA-256 of the build shown in About | Implemented | Hashes `Environment.ProcessPath` at runtime |
| VirusTotal link | Implemented | Links to the upload page — **not** to a specific report, because no build exists yet |
| GitHub repo linked | Implemented | Placeholder URL `github.com/itgotty/color-optimzer` — must be replaced with the real repo |
| "How it works" explains all three points | Implemented | About tab |
| No network traffic except LAN phone control | Implemented | No HTTP client anywhere in the app |

## Defects fixed during this phase

1. **Matrix composition order was inverted.** `BuildMatrix` multiplied each new
   step on the *left*, so contrast ran before saturation and the documented
   order was backwards. Now composed left-to-right in visual order.
2. **Gamma was a linear gain, not gamma.** A gain clips highlights and does not
   touch midtones — the exact opposite of the acceptance criterion. Gamma now
   goes through a real 3×256 LUT via `SetDeviceGammaRamp`, with the matrix gain
   kept only as a fallback when the LUT is unavailable (HDR, some drivers).
3. **Every slider tick wrote settings.json synchronously.** Debounced now.
4. **GPU detection returned the first registry adapter.** On a laptop that is
   usually the Intel iGPU, which would silently demote NVIDIA users to the
   fallback engine. Candidates are now ranked, discrete first.
5. **Display mode changes had no validation and no baseline.** Fixed as above.
6. **Tray icon was `SystemIcons.Application`.** Now the app icon.

## How to verify (once a compiler exists)

```powershell
dotnet build src/Whiter/Whiter.csproj -c Release
```

Then, in order: drag the slider and watch a photo; set 100 and confirm the
screen is untouched; restart and confirm the value persists; switch to a 4:3
preset in a borderless game; toggle HDR; quit and confirm the desktop colour is
restored.
