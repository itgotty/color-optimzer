# Verification results

> **Note (v2):** phone control and the QR encoder were removed. Sections about them below are kept as history only.

Recorded on the machine the code was written on, after .NET SDK **8.0.427** was
installed.

- OS: Windows 10.0.26200
- SDK: 8.0.427 (installed mid-project; the first four work rounds had none)
- Runtimes present: Microsoft.NETCore.App 6.0.36, Microsoft.WindowsDesktop.App
- Network: unavailable (all HTTPS requests fail with code `000`)

## 1. Compilation

```
dotnet build src/ColorOptimizer/ColorOptimizer.csproj -c Release
Build succeeded.
    0 Warning(s)
    0 Error(s)
```

One error was found and fixed on the first attempt: `CrosshairWindow` lives in
`ColorOptimizer.Views` and `MainWindow` was missing the `using`. Everything else
compiled as written — which is worth stating plainly, because ~3,900 lines had
been written without a compiler and the expectation was a long fix-up session.

## 2. Automated checks — 194 passed, 2 skipped, 0 failed

`dotnet run --project tests/ColorOptimizer.SmokeTests -c Release`

These are executable assertions, not a review. They cover the logic that does
not require a human at the screen.

### Colour matrix (Feature 1 & 4)

| Check | Result |
| --- | --- |
| Neutral settings produce the identity matrix | ok |
| Grey stays grey at 300% saturation | ok |
| 200% saturation increases the red/green spread | ok |
| 100% saturation leaves a colour untouched | ok |
| Contrast 200% brightens above-mid grey | ok |
| Contrast 50% pulls toward mid grey | ok |

The identity-matrix check is the numeric form of the "100% = pixel-identical"
acceptance criterion. The grey check proves the luminance weights do not
introduce a colour cast.

### Gamma ramp (Feature 4)

| Check | Result |
| --- | --- |
| Ramp has 768 entries, 0 → 0, 255 → full scale | ok |
| Neutral ramp is monotonic (driver requirement) | ok |
| Gamma 2.5 brightens midtones, 0.5 darkens them | ok |
| Boost clips at full scale but keeps black at black | ok |
| Green tint lowers red only, symmetric on blue | ok |

### Share codes (Feature 8)

| Check | Result |
| --- | --- |
| Code is 96 characters (limit 200) | ok |
| Round-trip preserves name, saturation, gamma, hue | ok |
| Alphabet contains no I, L, O or U | ok |
| Look-alike glyphs and lower case are tolerated | ok |
| A single flipped character is rejected | ok |
| Empty / null / garbage rejected without throwing | ok |
| Out-of-range values are clamped, not applied | ok |

**A real bug was found here.** The original design used Base64URL plus a fixed
substitution list (`0→O`, `1→l`, `I→l`). The test proved it could not work: the
substitution is lossy and no single direction recovers a character that three
different glyphs could have produced. An exhaustive search was then attempted
and is infeasible — a real code contains 15+ ambiguous positions, so the search
space is astronomical. The format now uses Crockford Base32, whose alphabet
excludes I, L, O and U, making the tolerance unambiguous *by construction*
rather than by guesswork. This is a deliberate deviation from the brief's
"Base64URL" suggestion, and it is documented in the code.

### Settings persistence

| Check | Result |
| --- | --- |
| Values survive write → read | ok |
| Built-in presets are seeded on load | ok |
| A Phase 1 format file still loads and keeps its values | ok |
| A corrupt file falls back to defaults instead of throwing | ok |
| `Save` is debounced; `Flush` writes on demand | ok |

The legacy-file check matters: users updating from Phase 1 have a settings file
with none of the newer sections, and it must not wipe their configuration.

### Presets and library

| Check | Result |
| --- | --- |
| Seven built-ins seeded, ids unique, seeding idempotent | ok |
| Applying a preset copies every colour value and marks it active | ok |
| Process lookup works, is case-insensitive, returns null for unknown | ok |
| Clone has its own process list and a new id | ok |
| Library loads, search by name/tag, empty query returns all | ok |
| Nonsense query returns nothing | ok |

### Phone control (Feature 9)

The hand-written HTTP parser and WebSocket framing are the code most likely to
hide a protocol bug, so they were exercised over a real loopback socket rather
than mocked.

| Check | Result |
| --- | --- |
| Server binds a port and builds a URL containing the token | ok |
| `GET /state` with the token returns 200 and the state JSON | ok |
| `GET /state` without a token is refused (401) | ok |
| `GET /state` with a wrong token is refused (401) | ok |
| Companion page is served and contains no absolute URL | ok |
| Unknown path returns 404 | ok |
| WebSocket handshake returns `101` with an accept key | ok |
| Socket receives the current state as the first frame | ok |
| A client text frame reaches the command handler | ok |
| Command values are clamped | ok |
| State is echoed after a command | ok |
| `Stop` clears the URL and running state | ok |

This does not prove the page renders on a phone — only that the transport works
and the boundary checks hold.

### System integration (read-only OS paths + the process watcher)

| Check | Result |
| --- | --- |
| Current display mode readable | ok — 1920x1200 @ 165 Hz |
| Resolutions enumerate | ok |
| Refresh rates enumerate for the current mode | ok — 165, 60 |
| At least one GPU adapter detected | ok |
| Detected vendor is known | ok |
| NVAPI initialisation does not throw | ok — **available and initialised** |
| HDR state query does not throw | ok — supported = true, enabled = false |
| Fullscreen detection does not throw | ok |
| SHA-256 of the running binary | ok — 64 hex chars |
| Watcher reports a started process | ok — real `cmd.exe` |
| Watcher reports the process exiting | ok |

Hardware detected on this machine, in the order the ranker produced:

```
NVIDIA GeForce RTX 4070 Laptop GPU (NVIDIA)
Intel(R) UHD Graphics              (Intel)
Parsec Virtual Display Adapter     (Unknown)
DisplayLink USB Device             (Unknown)
```

This is the first real evidence for Feature 3: the machine **is** an NVIDIA
system, `NvApi.Initialize()` returned true and `IsAvailable` was true, so the
driver path is taken rather than the AMD/Intel fallback. The actual vibrance
*value* was not driven, because changing it would alter the user's display.

Feature 5's detection engine is now verified end-to-end: a real child process
was started, the watcher reported it, it was killed, and the exit was reported.

### Skipped — display mode switching (Feature 2)

Every `CDS_TEST` in this session returns `DISP_CHANGE_FAILED` (-1), **including
a test of the mode that is already active**, and including a DEVMODE copied
straight back from `EnumDisplaySettings` unchanged. Forcing `dmSize` to 188 or
220 changes nothing. Enumeration works; validation and switching do not.

The likely cause is the virtual display adapter in the list above. This is
recorded as a skip rather than a pass, and the "unsupported mode is rejected"
check is skipped with it because it would pass vacuously while every mode fails.

**A related defect was found and fixed anyway:** the `DEVMODE` struct was 188
bytes, but the documented size of `DEVMODEW` is 220 — eight DWORDs were missing.
The struct now has the full layout, and the P/Invoke entry points are named
explicitly (`ChangeDisplaySettingsExW`) so an ANSI resolution cannot silently
shift every field. Whether these were the cause of the -1 cannot be determined
in this environment.

### Preset rules (Feature 5)

| Check | Result |
| --- | --- |
| Create adds the preset, writes the file, raises `Changed` | ok |
| Duplicate gets a unique name (`My look (2)`) and a new id | ok |
| A built-in cannot be deleted, and says why | ok |
| A user preset can be deleted | ok |
| Rename works **and is persisted across a reload** | ok |
| Binding accepts a full path and stores only the file name | ok |
| Rebinding moves the process instead of duplicating it | ok |
| `WatchedProcesses` reflects the bindings | ok |
| Unbind removes the binding | ok |
| Import avoids a duplicate name and is not marked built-in | ok |

**Two real defects were found here.**

1. `SettingsService` used `File.Replace` for the atomic swap. On this machine it
   failed, the exception was swallowed, and the result was that **every save
   after the first one was silently dropped** — you could change a setting, see
   it applied, close the app, and find the old value next time. Replaced with
   `File.Move(temp, path, overwrite: true)`.
2. `PresetService` persisted through the debounced `Save`, so a preset created
   moments before a crash was lost. Structural changes (create, rename, delete,
   bind) now use `SaveNow`; only the colour sliders stay debounced.

### Crosshair overlay (Feature 6)

Built the real WPF window on an STA thread — no screenshot involved.

| Check | Result |
| --- | --- |
| Dot, Cross, Circle, T and Picture each draw shapes | ok |
| Canvas is centred on the primary screen | ok |
| Offsets shift it by exactly the configured amount | ok |
| Click-through style (`WS_EX_TRANSPARENT`) is applied | ok |
| Layered style is applied | ok |
| Tool-window style is applied (stays out of Alt-Tab) | ok |
| Window is topmost and absent from the taskbar | ok |
| A missing PNG falls back to a visible shape | ok |

### QR code (Feature 9)

The QR encoder (`Services/QrCode.cs`) was written from the specification because
QRCoder needs a package restore that is impossible offline. It is verified three
ways, none of which trusts the encoder's own code paths:

| Check | Result |
| --- | --- |
| Six payloads round-trip through an independent decoder | ok |
| Every block has zero Reed-Solomon syndromes | ok |
| The generator polynomial matches the published QR table (`87, 229, 146, 149, 238, 102, 21`) | ok |
| Three finder patterns, alternating timing, dark module | ok |
| Matrix size is a valid QR version | ok |
| Oversized content is refused rather than truncated | ok |
| **A rendered bitmap reads back and decodes to the URL** | ok |

The last row is the important one: the test renders through the real
`RenderQrMatrix` used by the Phone tab, copies the pixels out, rebuilds the
module grid and decodes it. A wrong stride or a flipped row would fail there
even though the matrix itself was correct.

Writing the decoder found two real defects in the encoder: the second copy of
the format information was split 8+7 instead of 7+8 (which shifted the whole
data stream by one module), and the always-dark module was not treated as
reserved.

**Still not proven:** that a physical phone camera scans it. The code is
mathematically valid and renders correctly into a bitmap, but no phone has
looked at the screen.

### Dark Boost state machine (Feature 10)

Driven with an injected key source and an injected boost sink, so no real
keystroke is synthesised and the user's keyboard state is never touched.

| Check | Result |
| --- | --- |
| Holding the key applies a boost | ok |
| The gain is above 1 | ok |
| The chosen tint reaches the engine | ok — Green |
| The Fine Tune gamma is strengthened, not replaced | ok |
| The service reports itself active / inactive | ok |
| Releasing restores the base look | ok |
| A disabled service ignores the key | ok |
| An unparseable hotkey is inert instead of throwing | ok |
| Disposing while boosted releases | ok |

The last one matters: if the app is closed while the key is held, the screen
must not stay bright.

### Closing and minimised memory

The X used to hide the window to the tray, leaving the process alive without the
user asking for it. It now ends the process: any close path (the X, Alt+F4, the
tray menu) runs the full shutdown, which restores the gamma ramp and disposes the
magnification session.

Minimised is the state a background tool lives in, so it now costs the least:

| state | working set |
| --- | --- |
| window open | 203.3 MB |
| minimised | **17.5 MB** |
| 6 s later, still minimised | 18.6 MB |
| restored | 61.1 MB |

What happens on minimise: the game-icon cache is dropped, the effect watchdog slows
from 3 s to 15 s, the fullscreen poll from 1 s to 5 s, the Dark Boost key poll from
20 ms to 80 ms (it keeps working - pausing it would break the feature exactly when
a game is in front), then `GC.Collect` + `EmptyWorkingSet` + `SetProcessWorkingSetSize`.

The first attempt at this did nothing at all, because `Process.Handle` needs
`PROCESS_SET_QUOTA`, which locked-down sessions refuse. Using the pseudo-handle
`GetCurrentProcess()` (-1) fixed it and produced the numbers above.

### Dark Boost: why it did nothing, and the fix

Dark Boost is a gamma-ramp effect. The ramp is independent of the magnification
colour layer, but the call that writes it sat behind a guard:

```csharp
if (_magInitialized)
{
    _engine.VibranceFallbackFactor = ...;
    _engine.ApplySettings(_settings);   // this also writes the gamma ramp
}
```

On any machine where `MagSetFullscreenColorEffect` fails (this session: Win32 87),
`_magInitialized` stays false, so the ramp was never written and Dark Boost could
not possibly work — while the UI happily said "Armed".

Two changes:

1. The engine is applied unconditionally. Its matrix half fails gracefully; its ramp
   half still runs.
2. `GammaRampService.Apply()` now returns what `SetDeviceGammaRamp` actually said,
   and records the reason. It used to `return true` unconditionally, so a refused
   write looked like success.

The Dark Boost status line and the display self-test now report the ramp state
(`init`, `writable`, `refused`, `reason`) instead of leaving the user guessing.

Measured after the fix: with the colour layer still failing (Win32 87), Dark Boost
reports "On permanently" with no refusal, i.e. the ramp write is accepted and is no
longer tied to a layer that is not running.

### Library redesign (games only)

The curated "Library of looks" list and its search/filter UI were removed at the
user's request; the tab now shows only the games installed on the machine.

Each row shows the game's own icon (extracted from its executable), the name, the
process file and whether a look is stored. Rows are real `Button`s rather than
clickable Borders, so they can be reached with the keyboard and invoked through UI
Automation — a Border supports neither. Clicking a row selects it and reveals a
floppy-disk icon that saves the current colour settings as that game's look; a
look that already exists also gets a small remove icon.

Measured against the running executable with UI Automation:

```
Buttons in the Library tab:
  Quit | Rescan | Chained Together | Counter-Strike 2 | Grand Theft Auto V |
  Hearts of Iron IV | Steep | Tom Clancy's Rainbow Six Siege | Wallpaper Engine
  (no "Use" / "Copy code" buttons any more)

after invoking the "Chained Together" row:  Save current look for this game
after invoking that icon:                   preset "Chained Together" bound to ChainedTogether.exe
```

Icons come from `Icon.ExtractAssociatedIcon` on the game's own `.exe` — no
network, no store artwork, nothing invented.

### Cross-check against the commercial reference (PlexusX 2.1.13)

A decompiled copy of PlexusX was supplied as reference material. Reading it settled
two open questions without copying any of its code.

**1. The matrix orientation is confirmed.** PlexusX builds its saturation matrix in
the opposite layout to Color Optimizer's original one:

```
row0 = [Lr*(1-s)+s, Lr*(1-s), Lr*(1-s)]   -> weights by the OUTPUT channel
row1 = [Lg*(1-s),   Lg*(1-s)+s, Lg*(1-s)]
row2 = [Lb*(1-s),   Lb*(1-s),   Lb*(1-s)+s]
```

That is exactly the transpose of our row layout, and it puts the contrast offset at
indices 20-22 — the last row, as GDI+ documents. So the transposition added in v6
matches what a shipping product sends to `MagSetFullscreenColorEffect`.

**2. Exclusive fullscreen is not solved there either.** PlexusX has a method called
`MatrixCannotArrive` and a type `ExclusiveFullscreenEvidence` that reads
`HKCU/HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers` and
looks for the token `DISABLEDXMAXIMIZEDWINDOWEDMODE`. In other words the commercial
product also only *detects* the case and explains it; it does not make the layer
reach a true exclusive-fullscreen swap chain.

Its third path — a D3D11 shader that samples the desktop and applies the same 5x5
matrix — is a fallback for when the Magnification API will not start, not a way into
exclusive fullscreen. It also samples the desktop through the compositor.

**What was adopted:** Color Optimizer now reads the same registry layers for the foreground
game, so the hint names the exact game and states whether fullscreen optimisations
are the reason. Measured on this machine: no game has the opt-out set, so their
"exclusive" modes are composited and the layer should arrive.

**What cannot be adopted here:** the D3D11 fallback needs SharpDX or Vortice, i.e. a
NuGet restore, which this offline environment cannot do.

### Coverage across display modes, and the one hard limit

| Mode | Layer applies | Notes |
| --- | --- | --- |
| Windowed | yes | ordinary DWM composition |
| Borderless / windowed fullscreen | yes | the case the API is designed for |
| Exclusive fullscreen | **no** | the game owns the swap chain and bypasses DWM entirely |
| Multiple monitors | yes | the effect is desktop-wide, not per window |

Exclusive fullscreen cannot be covered without injecting into the game process.
That is the one thing Color Optimizer promised never to do, and it is also what
anti-cheat software flags. So the answer to "make it work everywhere" is honest:
every windowed and borderless mode works, exclusive fullscreen does not — the UI
detects it and says so instead of leaving the user guessing.

What *was* made reliable: the layer could previously disappear silently after a
display-mode change, a driver reset or a DWM restart. Now

- a 3-second watchdog reads the matrix back with `MagGetFullscreenColorEffect`
  and re-applies it when it no longer matches what we set, and
- `SystemEvents.DisplaySettingsChanged` triggers an immediate re-apply, so a
  resolution or refresh-rate switch restores the effect at once.

Both were added because "it stopped working after I changed resolution" is a
failure mode users cannot diagnose.

### Matrix orientation — why saturation turned everything magenta

Reported by the user: raising saturation turns the whole screen pink. Their
settings file was checked first and is neutral (saturation 100, hue 0, contrast
100, gamma 1), so the fault had to be in how the matrix is handed to Windows.

Color Optimizer builds row-vector matrices (`out_i = sum_j m[i,j] * in_j + m[i,4]`), which
is the natural form for saturation: each row sums to 1, so white stays white.
MAGCOLOREFFECT follows GDI+, which is column-vector — the documented examples put
the translation in the **last row** and read coefficients column-wise. The matrix
was therefore applied transposed, and the saturation matrix is not symmetric.

Measured consequence, applying the same built matrix both ways:

```
Saturation 300%
  white     row-wise (correct) -> (255, 255, 255)
            column-wise (what the driver did) -> (255, 0, 255)   <- magenta
  grey 50%  row-wise -> (127, 127, 127)
            column-wise -> (219, 0, 255)
  skin tone row-wise -> (255, 168, 76)
            column-wise -> (255, 0, 255)
```

`ColorEffectEngine.MatrixForApi` now transposes at the API boundary. Two further
defects fell out of the same root cause: the contrast offset was written into the
last column and therefore *ignored* by the driver (contrast only scaled, never
pivoted), and hue rotation ran backwards.

| Check | Result |
| --- | --- |
| White stays white at 150 / 200 / 300 % | ok |
| Grey stays neutral at 150 / 200 / 300 % | ok |
| Red/green spread still widens at every level | ok |
| Contrast offset reaches the driver (1.5 x 180 - 0.25 x 255 = 206) | ok |
| Identity survives the convention change | ok |

**Caveat:** this was derived from the documented convention and verified
numerically, not observed on screen — this session has no active composition, so
`MagSetFullscreenColorEffect` returns error 87. Confirmation has to come from a
user looking at the display.

### Saturation vs. vibrance, and an honest preview

Two things the user reported, both real:

1. **"Digital Vibrance and Saturation are the same."** They are. A 5x5 colour
   matrix can only scale saturation linearly, and two linear saturation stages
   compose into one (`S(a) * S(b) = S(a*b)`). Real vibrance protects
   already-saturated colours, which needs per-pixel work the Magnification API
   does not provide. The UI now says so instead of implying two different
   effects, and shows the combined result: "together they give about 225%".

2. **The "Original" preview row was useless.** The colour layer covers the whole
   screen, including Color Optimizer's own window, so a plainly drawn original swatch was
   filtered exactly like everything else — comparing two filtered rows told you
   nothing. The original row is now pre-compensated with the **inverse matrix**
   (3x3 adjugate solve) so it appears unchanged through the filter.

| Check | Result |
| --- | --- |
| Grey stays neutral through the inverse | ok |
| A mid grey round-trips exactly | ok |
| Transform, then invert, returns the input colour | ok |
| Identity inverts to itself | ok |

Where a sample is already fully saturated the inverse lands outside the
displayable range; that is impossible to restore, and the UI says so instead of
showing a wrong colour.

### Game detection in the Library (Feature 7 + 5)

The Library now lists the games installed on this PC, so a look can be saved per
game without typing process names. Sources: Steam (`libraryfolders.vdf` plus
every `appmanifest_*.acf`), Epic (`*.item` manifests) and GOG (registry).

Measured on this machine after tuning:

```
7 entries
  Chained Together                    ChainedTogether.exe   Steam
  Counter-Strike Global Offensive     cs2.exe               Steam
  Grand Theft Auto V                  PlayGTAV.exe          Epic
  Hearts of Iron IV                   hoi4.exe              Steam
  Steep                               Steep.exe             Steam
  Tom Clancy's Rainbow Six Siege      RainbowSix.exe        Steam
  Wallpaper Engine                    wallpaper64.exe       Steam
```

What the tuning fixed, all found by looking at real data:

| Problem | Cause | Fix |
| --- | --- | --- |
| Names like `appid_730` | This Steam install stores placeholder names in the manifest | fall back to the install folder name |
| `vconsole2.exe` for CS2 | largest-file heuristic | prefer a name match, then shallow depth |
| Dedicated-server tools (`hlds`, `hltv`) | they live inside a normal Steam library | exact-name noise list |
| .NET redistributable listed as a game | it is a Steam app | name noise list |
| Photoshop, Brave, ASUS service | generic "Programs and Features" registry scan | that scan was removed entirely |

End-to-end, driven through UI Automation against the running executable:
opened the Library tab, confirmed the "Your games" card, clicked "Save current
look" on the first row, and read the settings file back:

```
preset created: "Chained Together"  ->  processes: ChainedTogether.exe
```

`Scan()` itself is covered by parser tests (modern and legacy
`libraryfolders.vdf`, `appmanifest`, malformed manifest) plus a live scan.

### NVIDIA Digital Vibrance - the driver no longer exports the call

Measured on the RTX 4070 Laptop in this machine, with NVAPI itself reporting:

```
nvapi available        : True
initialise             : True (status 0: OK)
gpu handle taken       : True
set entry point        : False
get entry point        : False
GetDigitalVibrance     : status -3 (function not exported by this driver)
```

`nvapi_QueryInterface` returns a null pointer for both `NvAPI_GPU_GetDigitalVibrance`
(`0x0153BB0C`) and `NvAPI_GPU_SetDigitalVibrance` (`0x294D0804`). NVAPI initialises
and hands out a GPU handle, so the library is present and working; it simply no
longer serves the vibrance entry points. Whether the IDs moved or the functions
were withdrawn, the effect is the same: there is no driver-side vibrance to drive
on this machine.

This was a real defect, not merely an unsupported feature: the app decided
"NVIDIA detected + nvapi loaded -> driver mode", locked the slider to 0-100 and
called a function that resolved to null. The slider moved and nothing happened,
with no message.

### What was changed

1. Driver mode is chosen only when `NvAPI_GPU_SetDigitalVibrance` is actually
   exported. Otherwise the slider runs in engine mode (0-300, applied through the
   colour matrix) exactly as on AMD/Intel.
2. Every NVAPI call returns its `NvAPI_Status` instead of collapsing to a bool, so
   "no GPU" and "driver refused" can be told apart.
3. If the driver refuses at runtime, the app switches to engine mode immediately
   and explains why in the Color tab, instead of leaving a dead control.

### Verified after the fix

Driven through UI Automation against the running executable:

| Check | Result |
| --- | --- |
| Vibrance slider maximum | **300** (engine mode), not 100 |
| Hint text | "Your NVIDIA driver does not expose Digital Vibrance to apps, so Color Optimizer applies the same effect with its own engine." |
| Slider set to 150 by automation | ok |
| Persisted `Vibrance` | **50** - the 0-300 slider maps onto the stored 0-100 factor |
| Unhandled exception log | none |

**Not verified:** that the resulting screen change is visible. That still needs
eyes on the display. What is proven is that the slider now feeds the engine
instead of a dead NVAPI call.

### Live Windows APIs

| Check | Result |
| --- | --- |
| `MagInitialize` succeeds | **ok** |
| The engine wrapper behaves exactly like the raw API call | **ok** |
| Identity matrix accepted by `MagSetFullscreenColorEffect` | **ok earlier, skipped now** |
| Neutral settings apply cleanly | **ok earlier, skipped now** |
| Gamma LUT handle available on this display | **ok** |
| `Dispose` restores the display | **ok** |

This is the part that proves the core mechanism works on real hardware rather
than in arithmetic. On an earlier run — while the desktop was actively
composited — `MagSetFullscreenColorEffect` accepted the identity matrix and a
neutral configuration, and `Dispose` restored the display.

Later in the same session it started returning `FALSE` with **Win32 error 87**
(`ERROR_INVALID_PARAMETER`) for *any* matrix, including the identity, while
`MagGetFullscreenColorEffect` still answered — and returned a stale 120 %
saturation matrix left behind by a force-killed instance. At the same time
`Get-Process dwm` returned nothing, i.e. the session had lost its active
composition (a disconnected remote display does exactly this).

The test therefore asserts what can be asserted regardless of the environment —
that Color Optimizer's wrapper produces the same result as calling the API directly —
and skips the on-screen claim with the error code recorded. Neither the code nor
the matrix changed between the passing and the failing run.

## 3. Application start-up and end-to-end behaviour

`powershell -NoProfile -ExecutionPolicy Bypass -File tests/integration.ps1`
drives the real `ColorOptimizer.exe` against a throwaway data directory
(`COLOROPTIMIZER_DATA_DIR`), so the user's `%APPDATA%` is never touched. 14 checks, all
passing:

### Start-up with phone control and crosshair enabled

| Check | Result |
| --- | --- |
| The app is still running after 8 s | ok |
| No unhandled exception was logged | ok |
| The phone listener started and persisted its port | ok — port 54137 |
| A request without a session token is refused | ok — HTTP 401 |
| The main window is up | ok — title `Color Optimizer` |
| The crosshair overlay window is up | ok — title `Color Optimizer Crosshair` |

The 401 is meaningful: it proves the listener is bound, accepting TCP, parsing
HTTP and enforcing the token **inside the running application**, not only in
the unit test that hosted the server directly.

### Preset activation driven by a real process

A preset bound to `cmd.exe` (saturation 210, vibrance 30) with the desktop look
at 150:

| Check | Result |
| --- | --- |
| Desktop look untouched before the game | ok — 150 |
| Preset activates when the process starts | ok — 210 |
| Every value of the preset is applied | ok — vibrance 30 |
| The active preset is recorded | ok — `test-game` |
| The previous look returns when the process exits | ok — 150 |
| The active preset is cleared again | ok — empty |
| No unhandled exception was logged | ok |

This exercises the whole chain in one run: process watcher → dispatcher
marshalling → slider batch → colour engine → debounced persistence. Feature 5's
automation is no longer a code-reading claim.

## 4. Packaging

```
dotnet publish src/ColorOptimizer/ColorOptimizer.csproj -c Release -o dist
```

Produces `ColorOptimizer.exe` (193,536 bytes), `ColorOptimizer.dll`, `ColorOptimizer.deps.json`,
`ColorOptimizer.runtimeconfig.json`, `library.json`. The published executable was
launched and produced a `Color Optimizer` window.

### Which file the hash must cover

In a framework-dependent publish, `ColorOptimizer.exe` is only the apphost stub. Its
hash is **identical across different builds** — measured: a build from
13:46 and the earlier one from 13:15 both hash to
`B5F8206F…2A56`, while `ColorOptimizer.dll` changed every time. Publishing the exe hash
would therefore tell a user nothing about which build they downloaded.

`TrustService` now hashes the assembly that contains the code, and the About tab
labels it with the file name. Current build:

```
ColorOptimizer.dll  7EDD7D3511BD619EB7F3997B00FEDE37CCC02BE60353B1E7BD7796DB70AF81BC
ColorOptimizer.exe  B5F8206F59304191DA417930384E705563BDB68F3398AADF8516020C27FA2A56   (stub, constant)
```

The hash changes with every rebuild, which is the property that makes it
useful. A single-file publish puts everything back into the exe and the
distinction disappears.

`-r win-x64 --self-contained` fails here with `NU1301` because the runtime pack
comes from NuGet and there is no network. CI has network, so its single-file
publish is expected to work; that specific step has **not** been executed
anywhere yet.

## 5. Still unverified

These require a person at the machine. No claim is made about them.

| Item | Why it needs a human |
| --- | --- |
| Slider actually changes the screen | needs eyes on a display; also blocked while the session has no composition |
| No flicker while dragging | perceptual |
| Resolution / refresh / HDR switching | **blocked**: this session rejects every CDS_TEST; needs a machine with a physical display |
| Stretched 4:3 presets | needs a game in borderless mode |
| NVIDIA vibrance *value* | NVAPI initialises here, but changing the value would alter the user's display |
| Preset auto-switch on game start | the watcher engine is verified; the UI wiring to a real game is not |
| Crosshair visible over a game | geometry and window styles are verified; being drawn above a game is not |
| Dark Boost hold-key and ban warning flow | needs a key held |
| Phone control on a real phone | transport and handshake are tested over loopback; no phone has ever loaded the page |
| Frame rate / CPU cost of the overlay | needs a running game |

## Reproduce

```powershell
dotnet build src/ColorOptimizer/ColorOptimizer.csproj -c Release
dotnet run --project tests/ColorOptimizer.SmokeTests -c Release
dotnet publish src/ColorOptimizer/ColorOptimizer.csproj -c Release -o dist
```
