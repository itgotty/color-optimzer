# Acceptance walkthrough

Everything here needs a person at a physical display. It is the list of checks
no automated test can make. Budget ~15 minutes.

Start from a build:

```powershell
dotnet build src/Whiter/Whiter.csproj -c Release
src\Whiter\bin\Release\net8.0-windows\ColorOptimizer.exe
```

> Run this on a **local monitor**, not through a remote-desktop or Parsec
> session. Both the Magnification API and display-mode switching need an active
> composition; in a disconnected session they fail with error 87 / -1 and tell
> you nothing about the code.

## 1. The effect itself (Feature 1)

1. Open a photo with strong colours next to the app.
2. Drag Saturation to 300.

**Expect:** colours visibly saturate, no flicker while dragging, UI stays
responsive.

**Known and accepted:** pure reds and blues will clip toward white at 300 %. A
5×5 matrix cannot avoid that.

3. Drag back to 100.

**Expect:** the screen is indistinguishable from before.

## 2. Neutral state and exit (Feature 1)

1. Set 180 %, then quit from the tray.
2. Look at the desktop.

**Expect:** colours return to normal. If they do not, the gamma ramp restore
failed — that is a bug worth reporting.

## 3. Persistence (Feature 1)

1. Set 175 %, quit, relaunch.

**Expect:** still 175 %.

## 4. Borderless game (Feature 1)

1. Start any game in **borderless / windowed fullscreen**.
2. Alt-Tab to Color Optimizer and move the slider.

**Expect:** the game's colours change live.

3. Switch the game to **exclusive** fullscreen.

**Expect:** the effect is not visible, and Color Optimizer's Color tab shows the
fullscreen hint. This is expected behaviour, not a failure.

## 5. Resolution and refresh (Feature 2)

1. Display tab → pick a different resolution → Apply.

**Expect:** the mode switches, the choice survives a restart, and the previous
mode is restored if the driver refuses.

2. Pick a stretched 4:3 preset (1280×960) inside a borderless game.

**Expect:** the image stretches to fill the screen (aspect ratio off).

3. Try an HDR toggle if your monitor supports it.

**Expect:** the switch appears only when supported and actually changes HDR.

## 6. Vibrance (Feature 3)

1. On an NVIDIA machine, move Digital Vibrance and open NVIDIA Control Panel.

**Expect:** the driver's own vibrance value moves with the slider.

2. On AMD/Intel, move it and watch the screen.

**Expect:** a visible saturation change, applied by Color Optimizer's own engine.

## 7. Crosshair (Feature 6)

1. Enable the crosshair, try each of the five styles.

**Expect:** it sits at the centre of the primary screen.

2. Click through it in a windowed game, and drag something underneath.

**Expect:** clicks pass straight through.

3. Press the toggle hotkey (default F8).

**Expect:** it appears and disappears immediately. If it does nothing, another
app already owns F8 — the Crosshair tab says so.

## 8. Presets (Feature 5)

Already proven end-to-end by `tests/integration.ps1`, but worth one manual pass
with a real game: bind a look to the game's process name, start the game, and
confirm the look applies (and reverts on exit).

## 9. Dark Boost (Feature 10)

1. Enable it and read the warning — it is the honest one.

**Expect:** a confirmation dialog the first time only.

2. Hold Left Alt in a dark scene, release.

**Expect:** the scene brightens immediately, and returns instantly with no
flicker. Confirm the tint options (white / green / amber) and the strength
slider.

## 10. Phone control (Feature 9)

1. Phone tab → enable the listener.
2. Scan the QR code with the phone camera (same Wi-Fi).

**Expect:** the companion page opens and shows the current values.

3. Move a slider on the phone.

**Expect:** the PC changes within ~100 ms.

4. Turn the listener off.

**Expect:** the phone disconnects and the page stops updating.

## What to report back

For anything that fails, the useful details are: which step, what you saw, the
Windows version, and the GPU. `%APPDATA%\ColorOptimizer\error.log` is written for
unhandled exceptions — it should be absent after a clean run.
