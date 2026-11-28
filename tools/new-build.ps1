<#
.SYNOPSIS
    Publishes Color Optimizer and files the result as the next versioned build folder.

.DESCRIPTION
    Every run produces a self-contained snapshot:

        build\v1\
        build\v2\
        build\v3\   ...

    The next number is chosen automatically by scanning for the highest existing
    vN. Nothing is overwritten — an older build stays exactly as it was, which is
    the whole point of an archive.

    Each folder also gets a build-info.txt with the timestamp and the SHA-256 of
    ColorOptimizer.exe, the single self-contained file that is the whole app.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\new-build.ps1
#>

param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'

$project = Join-Path $Root 'src\ColorOptimizer\ColorOptimizer.csproj'
$dist = Join-Path $Root 'dist'
$builds = Join-Path $Root 'build'

if (-not (Test-Path $project)) {
    throw "Project not found: $project"
}

# The build number becomes the version the app reports, so "build\v14" and
# the stamp inside the app cannot drift apart.
$next = 1
$candidates = @(Get-ChildItem $builds -Directory | Where-Object { $_.Name -ne 'old' }) + `
    @(Get-ChildItem (Join-Path $builds 'old') -Directory -ErrorAction SilentlyContinue)

foreach ($dir in $candidates) {
    if ($dir.Name -match '^v(\d+)$') {
        $n = [int]$Matches[1]
        if ($n -ge $next) { $next = $n + 1 }
    }
}
$appVersion = "1.$next.0"

# Start from an empty dist so leftovers from older builds (like the former
# Whiter.exe/Whiter.dll) never end up in a new build folder.
if (Test-Path $dist) {
    Get-ChildItem $dist -Force | Remove-Item -Recurse -Force
}

Write-Host 'Publishing...'
# One self-contained exe: nobody has to install .NET to run it.
& dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=embedded `
    -p:Version=$appVersion -o $dist | Out-Host

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

New-Item -ItemType Directory -Path $builds -Force | Out-Null


$target = Join-Path $builds ('v' + $next)
New-Item -ItemType Directory -Path $target -Force | Out-Null

# robocopy: codes 0-7 are success, 8+ are real failures.
& robocopy $dist $target /E /NFL /NDL /NJH /NJS /R:1 /W:1 | Out-Null
if ($LASTEXITCODE -ge 8) {
    throw "robocopy failed with exit code $LASTEXITCODE"
}

# The hash identifies the code, so it is taken from the copy in the build folder
# and compared with the one that was just published. The two must be identical.
$exe = Join-Path $target 'ColorOptimizer.exe'
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash
$distHash = (Get-FileHash (Join-Path $dist 'ColorOptimizer.exe') -Algorithm SHA256).Hash
if ($hash -ne $distHash) {
    throw "SHA-256 mismatch between dist and build\v${next}: $distHash vs $hash"
}

$info = @(
    "Color Optimizer build v$next"
    "Created: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
    "ColorOptimizer.exe SHA-256: $hash"
    ""
    "ColorOptimizer.exe is the whole app. No .NET installation is needed."
) -join "`r`n"

Set-Content -Path (Join-Path $target 'build-info.txt') -Value $info -Encoding UTF8

# Old builds are archived: only the newest stays in build\, the rest goes to
# build\old\, so the folder always shows one current build. A build that is still
# running cannot be moved; that is reported, not fatal, and is retried next time.
$oldDir = Join-Path $builds 'old'
New-Item -ItemType Directory -Path $oldDir -Force | Out-Null

foreach ($dir in (Get-ChildItem $builds -Directory | Where-Object { $_.Name -match '^v(\d+)$' })) {
    if ($dir.FullName -eq $target) { continue }

    $dest = Join-Path $oldDir $dir.Name
    try {
        if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
        Move-Item -LiteralPath $dir.FullName -Destination $dest -ErrorAction Stop
        Write-Host "archived $($dir.Name) -> build\old"
    }
    catch {
        Write-Warning "could not archive $($dir.Name) (is it still running?): $($_.Exception.Message)"
    }
}
$size = [math]::Round(((Get-ChildItem $target -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)

Write-Host ''
Write-Host "Build v$next ready"
Write-Host ("  folder : {0}" -f $target)
Write-Host ("  size   : {0} MB" -f $size)
Write-Host ("  sha256 : {0}" -f $hash)
