; Inno Setup script for Color Optimizer.
;
; Build order matters: the publish step must run first, because this script
; packages dist\ColorOptimizer.exe rather than rebuilding it.
;
;   dotnet publish src/ColorOptimizer/ColorOptimizer.csproj -c Release -r win-x64 ^
;       --self-contained false -p:PublishSingleFile=true -o dist
;   iscc installer\coloroptimizer.iss
;
; PrivilegesRequired=lowest keeps the installer consistent with the app: both
; run as a normal user, so nothing in this product ever asks for UAC.

#define MyAppName "Color Optimizer"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Color Optimizer"
#define MyAppUrl "https://github.com/itgotty/color-optimzer"
#define MyAppExeName "ColorOptimizer.exe"

[Setup]
AppId={{6C1F3B52-8A4E-4C0B-9F1D-2E7A5C9B4D31}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}/issues
AppUpdatesURL={#MyAppUrl}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=ColorOptimizer-Setup-{#MyAppVersion}
SetupIconFile=..\src\ColorOptimizer\Assets\coloroptimizer.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
; Packages whatever the publish step produced. This is deliberately a folder
; glob rather than a single ColorOptimizer.exe: a single-file publish yields one exe,
; a framework-dependent publish yields exe + dll + deps/runtimeconfig. Both are
; valid distributions, and the installer should not care which one it got.
Source: "..\dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\src\ColorOptimizer\library.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The per-user settings and library live in %APPDATA%\ColorOptimizer and are left in
; place on purpose: an uninstall should not silently delete the user's looks.
Type: filesandordirs; Name: "{app}"
