# Building Color Optimizer

## Requirements

- **.NET 8 SDK** (the runtime alone is not enough — `dotnet build` needs the SDK).
  Verify with `dotnet --list-sdks`; it must print an `8.x` line.
- Windows 10 or 11 (the app targets `net8.0-windows` with WPF).
- No NuGet packages are referenced, so the build works fully offline.

## Build

```powershell
dotnet build src/ColorOptimizer/ColorOptimizer.csproj -c Release
```

Output: `src/ColorOptimizer/bin/Release/net8.0-windows/ColorOptimizer.exe`

## Run

```powershell
dotnet run --project src/ColorOptimizer/ColorOptimizer.csproj
```

or launch the built executable directly.

## Publish a distributable

```powershell
dotnet publish src/ColorOptimizer/ColorOptimizer.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

`--self-contained false` requires the .NET 8 Desktop Runtime on the target
machine. For a machine that has nothing installed, drop the flag and use
`--self-contained true`; the output grows to roughly 150 MB.

## Hash for the release notes

```powershell
Get-FileHash dist/ColorOptimizer.exe -Algorithm SHA256
```

The About tab shows the SHA-256 of the *running* executable, so the published
hash and the in-app hash must match for the trust claim to hold.

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| `NETSDK1045` / `NETSDK1100` | SDK is older than 8, or you are not on Windows. |
| `EnableWindowsTargeting` warning | Expected on non-Windows hosts; harmless here. |
| No colour change at all | Exclusive fullscreen does not render the layer — use Borderless. |
| Gamma slider does nothing | HDR is on; the GPU LUT is bypassed in HDR mode. |
