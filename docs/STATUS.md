# Color Optimizer — Implementation Status

Updated after the first successful build. Numbers here come from
[VERIFICATION.md](VERIFICATION.md), not from intent.

- **Compiles:** yes — `Build succeeded. 0 Warning(s) 0 Error(s)`
- **Automated checks:** 194 passing, 2 skipped (environment), 0 failing
- **Runs:** verified on this machine (window opens, live Magnification API works)
- **Interaction-level acceptance:** **not** verified — needs a person at a
  screen with a game running

## Summary

| # | Feature | Logic | UI | Compiles | Behaviour verified |
| --- | --- | --- | --- | --- | --- |
| 1 | Saturation 100–300% | ✅ | ✅ | ✅ | partial — matrix, API and preview inverse proven; on-screen effect not |
| 2 | Resolution / Refresh / HDR / 4:3 | ✅ | ✅ | ✅ | blocked — session rejects every CDS_TEST |
| 3 | Digital Vibrance (NVAPI + fallback) | ✅ | ✅ | ✅ | ✅ fallback verified — this NVIDIA driver exports no vibrance call, engine applies it |
| 4 | Fine Tune (hue / contrast / gamma) | ✅ | ✅ | ✅ | partial — maths and LUT proven, on-screen not |
| 5 | Per-game presets | ✅ | ✅ | ✅ | **✅ end-to-end** — preset applied on process start, restored on exit |
| 6 | Crosshair overlay | ✅ | ✅ | ✅ | partial — window verified visible with click-through styles; not over a game |
| 7 | Library of looks | ✅ | ✅ | ✅ | ✅ curated looks + **installed-game detection** verified end-to-end |
| 8 | Share codes | ✅ | ✅ | ✅ | ✅ round-trip, tamper, look-alike tested |
| 9 | Phone control | ✅ | ✅ | ✅ | partial — listener + token proven in the running app, QR proven; no physical phone |
| 10 | Dark Boost | ✅ | ✅ | ✅ | partial — state machine and ramp verified; a real keystroke is not |
| 11 | UI/UX behaviour | ✅ | partial | ✅ | ❌ perceptual |
| 12 | Trust & transparency | ✅ | ✅ | ✅ | ✅ hash computed and matches the build |

## Notable findings during verification

1. **Share-code look-alike tolerance was broken by design.** Base64URL uses
   0, O, 1, l and I as five distinct symbols, so the specified normalisation
   corrupts valid codes and cannot be made to work by any fixed substitution.
   Replaced with Crockford Base32 (alphabet excludes I, L, O, U), which makes
   the tolerance exact rather than best-effort. Codes are 96 characters, well
   inside the 200 limit.
2. **`SettingsService` was untestable** because the path was hard-coded to
   `%APPDATA%`. The directory is now injectable, which allowed the persistence,
   legacy-migration and corridor cases to be tested for real.
3. The rest compiled as written; one missing `using` was the only build error.
4. **Every save after the first one was being dropped.** `SettingsService` used
   `File.Replace` for its atomic swap; it threw, the exception was swallowed, and
   settings silently stopped persisting. Only a test that renamed a preset and
   then reloaded the file could have caught it.
5. **Preset changes were only debounced.** Creating, renaming or deleting a look
   could be lost if the app died within 400 ms. Structural changes now write
   immediately; only the colour sliders stay debounced.
6. **`DEVMODE` was 188 bytes instead of 220.** Eight DWORDs were missing, which
   is enough for `ChangeDisplaySettingsEx` to reject any mode change. The struct
   now has the full documented layout and the `…W` entry points are named
   explicitly.

## Deliberate deviations from the brief

| Brief | What was built | Why |
| --- | --- | --- |
| Base64URL share codes | Crockford Base32 | Look-alike tolerance cannot work in Base64URL (see above) |
| QRCoder for phone pairing | ~200 lines of own QR encoder (byte mode, level L, versions 1–10) | Package restore impossible offline; an own encoder is testable and removes a dependency |
| WMI / WinEventHook game detection | 2 s process-name poll | Avoids the `System.Management` dependency and misses fewer cases |
| `HttpListener` for phone control | Hand-written `TcpListener` HTTP/WebSocket | `HttpListener` needs a URL ACL or admin; the manifest is `asInvoker` |
| Gamma via the colour matrix | `SetDeviceGammaRamp` LUT | A 5×5 matrix is linear and physically cannot bend midtones |
| Library thumbnails as PNGs | Generated gradients | Shipping images that claim to show a look would be fabrication |

## Infrastructure

| Item | Status |
| --- | --- |
| GitHub Actions build + publish + hash | written, **never run** (no network) |
| Release attachment on `v*` tag | written, **never run** |
| Offline publish (no RID) | ✅ executed, produces `dist/` |
| Single-file publish | ❌ `NU1301` — runtime pack needs NuGet |
| Installer script (Inno Setup) | written, **never run** — no `iscc` here |
| Smoke tests | ✅ 194 checks, executed |
| Integration script | ✅ 14 checks, executed against the real executable |

## What to do next, in order

1. **Interactive acceptance pass.** Walk `PHASE1-ACCEPTANCE.md` with a game in
   borderless mode. This is the only way the remaining ❌ rows move.
2. **Phone control on real devices.** It is the least trustworthy code in the
   project — a hand-written WebSocket implementation that has never sent a byte.
3. **QR code** once package restore is possible.
4. **Installer run** on a clean VM to confirm it produces a working install.
5. **NVAPI check on an NVIDIA machine** — the function IDs are from the public
   NVAPI surface but were never exercised against a driver.
