# Installer

The installer is an [Inno Setup](https://jrsoftware.org/isinfo.php) script:
`installer/coloroptimizer.iss`.

## Why Inno Setup

- Single self-contained `ColorOptimizer-Setup-1.0.0.exe`, no bootstrapper chain.
- Free, and the script is plain text — anyone can read exactly what the
  installer does, which matters for a product whose pitch is "verify it
  yourself".
- `PrivilegesRequired=lowest`, matching the app's `asInvoker` manifest. Nothing
  in Color Optimizer ever asks for UAC.

## Build

```powershell
# 1. produce the payload (works offline; no RID pack needed)
dotnet publish src/ColorOptimizer/ColorOptimizer.csproj -c Release -o dist

# 2. produce the installer
iscc installer\coloroptimizer.iss
```

Output: `dist/ColorOptimizer-Setup-1.0.0.exe`

Two publish shapes are supported and the installer packages either:

| Command | Result | Needs |
| --- | --- | --- |
| `dotnet publish -c Release -o dist` | folder: `ColorOptimizer.exe` + `ColorOptimizer.dll` + deps | .NET 8 Desktop Runtime on the target |
| `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist` | one self-contained exe | nothing on the target; pulls the runtime pack from NuGet |

**Verified limitation:** the RID-based forms (`-r win-x64`) fail with `NU1301`
on a machine without internet, because the runtime pack comes from NuGet. The
folder publish above works fully offline and is what was actually built here.

## Not signed

The installer is not code-signed, so SmartScreen shows "unknown publisher". The
release notes publish the SHA-256 of both `ColorOptimizer.exe` and the setup file. That
is the honest situation: a certificate costs money, and the alternative to
signing is publication, not concealment.

## What the installer does not do

- Does not write to `%APPDATA%\ColorOptimizer` — settings are created on first run.
- Does not delete `%APPDATA%\ColorOptimizer` on uninstall, so looks survive.
- Does not register a service, a driver, or a startup entry.
