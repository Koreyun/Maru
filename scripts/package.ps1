<#
.SYNOPSIS
    Builds the Maru installer (Setup.exe) and update package with Velopack. Local only.

.DESCRIPTION
    1. dotnet build -c Release (the whole solution).
    2. Publishes the shell (Maru.exe) and maru-agent self-contained for win-x64, each to its own
       staging folder, then merges them into one folder (artifacts\publish). Files both
       programs ship must be identical, or be listed in $ResolvedCollisions below with the
       reason; anything else stops the script so a person decides.
    3. Adds LICENSE and THIRD-PARTY-NOTICES.md, and libmpv-2.dll only if asked: -BundleLibMpv
       (the pinned build that "Install video player" put in %LOCALAPPDATA%\Maru\mpv) or -LibMpv
       (any file you name, or COUCH_LIBMPV). Off by default. The script never downloads anything.
    4. Checks that neither program asks Windows for administrator rights (no requireAdministrator
       or highestAvailable in its embedded manifest): Maru installs and runs per user.
    5. vpk pack: pack id MaruApp, title Maru, main exe maru-agent.exe, the version from
       Directory.Build.props (or -Version), a Start menu shortcut "Maru" (it starts the tray)
       and Maru's icon, on Velopack's one channel (win), output in the feed folder (-Feed,
       default artifacts\releases).
    6. Checks the update feed: this version's full package is there and releases.win.json lists it
       and every earlier release kept in the feed folder (never deleted without -Clean), so vpk
       makes a delta package from the one before.

    To make a new version: raise <Version> in Directory.Build.props (the only place it is set;
    0.1.0 -> 0.1.1), commit, then run this script. See docs/PACKAGING.md, "Raising the version".

    Nothing is installed, signed, uploaded or run. See docs/PACKAGING.md.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\package.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -Clean
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -Feed D:\MaruFeed
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -BundleLibMpv
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -LibMpv D:\mpv-dev\libmpv-2.dll -LibMpvSource https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/<tag>
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    # The update feed folder: vpk writes Setup.exe, the packages and releases.win.json here, beside
    # the earlier releases already in it (kept, so the new version gets a delta package). Point
    # UpdateSource at the same folder and installed copies follow it. Default artifacts\releases.
    [string]$Feed = '',
    # Delete the feed folder (-Feed, default artifacts\releases) first. Without it, earlier releases stay so vpk can make delta
    # packages, and packing a version that is already there is refused.
    [switch]$Clean,
    # Package this version instead of the one in Directory.Build.props (for example from a git
    # tag in CI, or a second local version to test updates). Leave empty normally.
    [string]$Version = '',
    # Optional: a libmpv-2.dll you already have, to ship next to maru-agent.exe so video plays
    # without a separate step. Default: the COUCH_LIBMPV environment variable; empty = not bundled.
    # The script only copies the file you name; it never downloads one.
    [string]$LibMpv = $env:COUCH_LIBMPV,
    # Required with -LibMpv: where the exact source of that build is (mpv, FFmpeg and the other
    # libraries in it, at the versions built), so the installer meets the GPL's source obligation.
    # Written into licenses\libmpv.txt. Default: COUCH_LIBMPV_SOURCE.
    [string]$LibMpvSource = $env:COUCH_LIBMPV_SOURCE,
    # Optional, off by default: bundle the libmpv-2.dll that Maru's own "Install video player"
    # installed on this PC (%LOCALAPPDATA%\Maru\mpv, or MARU_DATA_ROOT's), only when its note
    # (libmpv-2.maru.txt) says it is the pinned build (VideoPlayerRelease.Pinned, 20261111); the
    # source address is then that build's release. -LibMpv wins when both are given.
    [switch]$BundleLibMpv
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$staging = Join-Path $artifacts 'staging'
$publish = Join-Path $artifacts 'publish'
# A relative -Feed is taken from the repository root (never .NET's own current folder).
$releases = if (-not $Feed) { Join-Path $artifacts 'releases' }
    elseif ([IO.Path]::IsPathRooted($Feed)) { [IO.Path]::GetFullPath($Feed) }
    else { [IO.Path]::GetFullPath((Join-Path $root $Feed)) }
# Velopack's one channel. Installed copies (0.1.0 and 0.1.1 included) look for releases.win.json,
# so another channel would strand them. Release candidates and releases share it.
$Channel = 'win'

# The install folder is %LOCALAPPDATA%\<PackId>, and Velopack's uninstaller empties that folder.
# Maru keeps settings, logs and the library in %LOCALAPPDATA%\Maru (and Couch's old data stays in
# %LOCALAPPDATA%\Couch), so the pack id must NOT be "Maru" or "Couch" (and never "CouchMode", the
# prototype's folder). Core's Brand.PackId says the same. The name people see is $PackTitle.
$PackId = 'MaruApp'
$PackTitle = 'Maru'
$PackAuthors = 'Noah Gam'
$MainExe = 'maru-agent.exe'
$ShellExe = 'Maru.exe'
# One Start menu shortcut, "Maru", straight in the Start menu (StartMenuRoot; StartMenu would put it
# in a folder named after the authors). Velopack's shortcut starts maru-agent.exe with no arguments
# and vpk has no option to add any, so an installed maru-agent started bare starts the tray, live,
# in a hidden console (Core Install/LaunchRules); a build-folder copy still prints its help.
# No Desktop shortcut.
$Shortcuts = 'StartMenuRoot'
# Setup.exe's icon: Maru's mark (maru-agent.exe and Maru.exe carry the same one, so the shortcut shows it too).
$Icon = Join-Path $root 'src\Couch.Agent\maru.ico'

# Files both programs ship in different builds, and which copy goes in the shared folder.
# maru-agent targets net10.0-windows with Windows Forms; the shell (Maru.exe) targets plain net10.0.
$ResolvedCollisions = @{
    # The Windows Desktop runtime's copies (a superset of the base runtime's); the agent needs them.
    'Microsoft.VisualBasic.dll'           = 'agent'
    'System.Drawing.dll'                  = 'agent'
    # Same SQLitePCLRaw version (2.1.x); the agent gets the net6.0-windows build, the shell the
    # net6.0 one. Same assembly version and API; the Windows build runs the shell on Windows.
    'SQLitePCLRaw.provider.e_sqlite3.dll' = 'agent'
    # Same package (10.0.x) for the DPAPI key store; the agent's net10.0-windows target gets the
    # Windows-specific build, the shell the portable one that also calls DPAPI on Windows.
    'System.Security.Cryptography.ProtectedData.dll' = 'agent'
    # QRCoder (the shell's QR codes) pulls in the 6.0 packages; the agent has the Windows Desktop
    # runtime's 10.0 copies, which are compatible. The shell only uses QRCoder's matrix, never its
    # System.Drawing output, so the newer copy is safe for both.
    'System.Drawing.Common.dll'           = 'agent'
    'Microsoft.Win32.SystemEvents.dll'    = 'agent'
}

function Invoke-Step([string]$what, [scriptblock]$action) {
    Write-Host "==> $what" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" }
}

Push-Location $root
try {
    [xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
    # PowerShell names are not case-sensitive: $Version (the parameter) and $version are one variable.
    $propsVersion = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
    if (-not $propsVersion) { throw 'No <Version> in Directory.Build.props' }
    if ($Version) {
        if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "-Version must look like 1.2.3 (got '$Version')" }
        Write-Host "Version $Version given (Directory.Build.props says $propsVersion)"
    }
    else { $Version = $propsVersion }
    $version = $Version
    $versionProp = "-p:Version=$version"
    # The pinned build Maru installs (src/Couch.Core/Install/VideoPlayerInstaller.cs).
    $PinnedMpvBuild = '20261111'
    if ($BundleLibMpv -and -not $LibMpv) {
        $dataRoot = if ($env:MARU_DATA_ROOT) { $env:MARU_DATA_ROOT } else { $env:LOCALAPPDATA }
        $mpvFolder = Join-Path (Join-Path $dataRoot 'Maru') 'mpv'
        $note = Join-Path $mpvFolder 'libmpv-2.maru.txt'
        if (-not (Test-Path $note)) {
            throw ("-BundleLibMpv: no Maru-installed libmpv at $mpvFolder (no libmpv-2.maru.txt). " +
                "Use 'Install video player' in Maru first, or name a DLL with -LibMpv and -LibMpvSource.")
        }
        $build = (Get-Content $note | Where-Object { $_ -like 'build=*' } | Select-Object -First 1) -replace '^build=', ''
        if ($build -ne $PinnedMpvBuild) { throw "-BundleLibMpv: the installed libmpv is build '$build', not the pinned $PinnedMpvBuild" }
        $LibMpv = Join-Path $mpvFolder 'libmpv-2.dll'
        if (-not $LibMpvSource) { $LibMpvSource = "https://github.com/shinchiro/mpv-winbuild-cmake/releases/tag/$PinnedMpvBuild" }
        Write-Host "Bundling the installed libmpv build $build from $mpvFolder"
    }
    $bundleMpv = [bool]$LibMpv
    if ($bundleMpv) {
        if (-not (Test-Path $LibMpv -PathType Leaf)) { throw "-LibMpv: no file at $LibMpv" }
        if ((Split-Path -Leaf $LibMpv) -ne 'libmpv-2.dll') { throw "-LibMpv must name a file called libmpv-2.dll (got $LibMpv); Maru looks for that name" }
        if (-not $LibMpvSource) {
            throw ("-LibMpv needs -LibMpvSource (or COUCH_LIBMPV_SOURCE): where the exact source of that libmpv build is. " +
                "libmpv and FFmpeg are GPL; shipping the DLL means offering its source. See docs/PACKAGING.md, 'Bundling libmpv'.")
        }
    }
    foreach ($required in 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'licenses') {
        if (-not (Test-Path (Join-Path $root $required))) { throw "$required missing at the repository root; the installer must carry it" }
    }
    # The feed is only ever a folder of release files: never Maru's data, the install, or the prototype's.
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    foreach ($real in 'Maru', 'MaruApp', 'Couch', 'CouchMode', 'big screen gaming (og)') {
        $p = [IO.Path]::GetFullPath((Join-Path $local $real)).TrimEnd('\') + '\'
        $f = $releases.TrimEnd('\') + '\'
        if ($f.StartsWith($p, [StringComparison]::OrdinalIgnoreCase) -or $p.StartsWith($f, [StringComparison]::OrdinalIgnoreCase)) {
            throw "-Feed '$releases' overlaps $p; choose a folder of its own"
        }
    }
    Write-Host "$PackTitle $version ($PackId, $Runtime, channel $Channel) -> $releases"
    if ($Clean -and (Test-Path $releases)) { Remove-Item $releases -Recurse -Force }
    if (Test-Path (Join-Path $releases "$PackId-$version-full.nupkg")) {
        throw "$releases already holds $version. Raise <Version> in Directory.Build.props, or run with -Clean to start the releases folder over."
    }

    Invoke-Step 'dotnet tool restore (vpk)' { dotnet tool restore }
    Invoke-Step "dotnet build -c $Configuration" { dotnet build (Join-Path $root 'Couch.slnx') -c $Configuration -v minimal $versionProp }

    foreach ($dir in $staging, $publish) {
        if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    }

    $shellOut = Join-Path $staging 'shell'
    $agentOut = Join-Path $staging 'agent'
    Invoke-Step "publish the shell ($ShellExe)" {
        dotnet publish (Join-Path $root 'src\Couch.Shell\Couch.Shell.csproj') -c $Configuration -r $Runtime --self-contained -o $shellOut -v minimal $versionProp
    }
    Invoke-Step 'publish maru-agent' {
        dotnet publish (Join-Path $root 'src\Couch.Agent\Couch.Agent.csproj') -c $Configuration -r $Runtime --self-contained -o $agentOut -v minimal $versionProp
    }

    Write-Host '==> merge into one folder' -ForegroundColor Cyan
    $problems = @()
    $resolved = 0
    $agentFiles = Get-ChildItem $agentOut -Recurse -File
    $agentByPath = @{}
    foreach ($f in $agentFiles) { $agentByPath[$f.FullName.Substring($agentOut.Length + 1)] = $f }
    foreach ($f in Get-ChildItem $shellOut -Recurse -File) {
        $rel = $f.FullName.Substring($shellOut.Length + 1)
        if (-not $agentByPath.ContainsKey($rel)) { continue }
        if ((Get-FileHash $f.FullName).Hash -eq (Get-FileHash $agentByPath[$rel].FullName).Hash) { continue }
        if ($ResolvedCollisions[$rel] -eq 'agent') {
            Write-Host ("    {0}: shell {1}, agent {2} -> agent's copy" -f $rel, $f.VersionInfo.FileVersion, $agentByPath[$rel].VersionInfo.FileVersion)
            $resolved++
        }
        else {
            $problems += ("{0}: shell {1}, agent {2}" -f $rel, $f.VersionInfo.FileVersion, $agentByPath[$rel].VersionInfo.FileVersion)
        }
    }
    if ($problems) {
        throw ("maru-agent and the shell ($ShellExe) ship different copies of these files. Align the package " +
            "versions, or add the file to `$ResolvedCollisions in scripts\package.ps1 with the reason:`n  " + ($problems -join "`n  "))
    }
    # Shell first, then the agent on top: the agent's copy wins every resolved collision.
    New-Item -ItemType Directory -Force $publish | Out-Null
    Copy-Item (Join-Path $shellOut '*') $publish -Recurse -Force
    Copy-Item (Join-Path $agentOut '*') $publish -Recurse -Force
    foreach ($exe in $MainExe, $ShellExe) {
        if (-not (Test-Path (Join-Path $publish $exe))) { throw "$exe missing from $publish" }
    }
    # The licence and notices travel with the programs (GPL-3.0 sections 4 and 6: a copy of the
    # licence with every copy; THIRD-PARTY-NOTICES.md carries the MIT/BSD/OFL notices of what ships).
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $publish 'LICENSE.txt')
    Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') (Join-Path $publish 'THIRD-PARTY-NOTICES.md')
    # The long notices files THIRD-PARTY-NOTICES.md points at (the .NET runtime's, Skia and
    # HarfBuzz's native libraries', the Apache-2.0 and OFL texts), next to the programs too.
    $licenseFolder = Join-Path $publish 'licenses'
    New-Item -ItemType Directory -Force $licenseFolder | Out-Null
    Copy-Item (Join-Path (Join-Path $root 'licenses') '*') $licenseFolder
    if ($bundleMpv) {
        Copy-Item $LibMpv (Join-Path $publish 'libmpv-2.dll')
        $licenses = Join-Path $publish 'licenses'
        New-Item -ItemType Directory -Force $licenses | Out-Null
        $hash = (Get-FileHash $LibMpv -Algorithm SHA256).Hash
        $info = (Get-Item $LibMpv).VersionInfo
        @(
            'libmpv-2.dll, shipped next to maru-agent.exe so Maru can play video.'
            ''
            'mpv is free software under the GNU GPL version 2 or later (LGPL 2.1 or later when'
            'built without its GPL parts). This build also contains FFmpeg and other libraries,'
            'under the GPL or LGPL. Maru as a whole is GPL-3.0-or-later; see LICENSE.txt.'
            ''
            'The complete corresponding source code of this exact build is available here:'
            "  $LibMpvSource"
            'If that address stops working, ask the Maru project for the source. This offer is'
            'valid for at least three years and for as long as this version of Maru is offered.'
            ''
            "File version: $($info.FileVersion)"
            "SHA-256:      $hash"
        ) | Set-Content -Encoding UTF8 (Join-Path $licenses 'libmpv.txt')
        Write-Host "    bundled libmpv-2.dll ($hash), source: $LibMpvSource"
    }
    else {
        Write-Host '    libmpv-2.dll not bundled (no -BundleLibMpv / -LibMpv); the player screen offers "Install video player"'

    }
    # Per user, no administrator prompt: Velopack installs into %LOCALAPPDATA%, and neither program
    # may ask for elevation in its embedded manifest (the shell's is src\Couch.Shell\app.manifest).
    Write-Host '==> check that neither program asks for administrator rights' -ForegroundColor Cyan
    foreach ($exe in $MainExe, $ShellExe) {
        $text = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes((Join-Path $publish $exe)))
        $levels = @([regex]::Matches($text, 'requestedExecutionLevel\s+level\s*=\s*["'']([A-Za-z]+)["'']') | ForEach-Object { $_.Groups[1].Value })
        if ($levels | Where-Object { $_ -in 'requireAdministrator', 'highestAvailable' }) {
            throw "$exe asks for administrator rights in its manifest ($($levels -join ', ')); Maru must install and run per user"
        }
        $said = if ($levels) { 'requestedExecutionLevel ' + ($levels -join ', ') } else { 'no requestedExecutionLevel (runs as the user)' }
        Write-Host "    ${exe}: $said"
    }

    $count = (Get-ChildItem $publish -Recurse -File).Count
    Write-Host "    $count files in $publish ($resolved resolved collisions)"

    New-Item -ItemType Directory -Force $releases | Out-Null
    Invoke-Step 'vpk pack' {
        dotnet vpk pack --packId $PackId --packVersion $version --packDir $publish --mainExe $MainExe `
            --packTitle $PackTitle --packAuthors $PackAuthors --runtime $Runtime --outputDir $releases `
            --channel $Channel --shortcuts $Shortcuts --icon $Icon
    }

    # The update feed: this version's full package, and releases.win.json listing it together with
    # every earlier release still in the folder (kept so installed copies can update by delta or full).
    Write-Host '==> check the update feed' -ForegroundColor Cyan
    $full = Join-Path $releases "$PackId-$version-full.nupkg"
    $feed = Join-Path $releases "releases.$Channel.json"
    if (-not (Test-Path $full)) { throw "vpk did not write $full" }
    if (-not (Test-Path $feed)) { throw "vpk did not write $feed" }
    $listed = @((Get-Content $feed -Raw | ConvertFrom-Json).Assets | ForEach-Object { $_.Version } | Sort-Object -Unique)
    $suffix = '-full.nupkg'
    $kept = @(Get-ChildItem $releases -Filter "$PackId-*$suffix" | ForEach-Object { $_.Name.Substring($PackId.Length + 1, $_.Name.Length - $PackId.Length - 1 - $suffix.Length) })
    foreach ($v in $kept) {
        if ($listed -notcontains $v) { throw "releases.win.json does not list $v, whose full package is in $releases; installed copies would not find it" }
    }
    Write-Host ("    feed lists: {0}" -f ($listed -join ', '))
    if ($kept.Count -gt 1 -and -not (Test-Path (Join-Path $releases "$PackId-$version-delta.nupkg"))) {
        Write-Host "    no delta package for $version; updates download the full package" -ForegroundColor Yellow
    }

    Write-Host ''
    Write-Host "Done. Output in $releases" -ForegroundColor Green
    Get-ChildItem $releases -File | Sort-Object Name | ForEach-Object {
        Write-Host ("  {0,-40} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB))
    }
}
finally {
    Pop-Location
}
