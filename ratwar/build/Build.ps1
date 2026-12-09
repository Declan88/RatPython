<#
.SYNOPSIS
RatWar's shipping build: pack the assets, publish the game with NativeAOT, check the result, and (only when asked)
mirror it into a Steam content folder and upload it.

.DESCRIPTION
Steps (each stops the build on failure):
  1. version      RatGameInstance.Version (Rat.Game/Framework/RatFramework.cs); -Upload raises its last number first
                  (0.2.0 -> 0.2.1), as the Python build does: lobbies only take players on the same version.
  2. pack         engine/tools/Rat.Packer: ratwar/assets + engine/content -> <out>/assets (pack.idx + pk/*.dat),
                  verified. Uses steam_info/secrets/asset_key.bin (git-ignored; made on the first run if missing).
                  KEEP IT SAFE and never commit it: a new key re-encrypts everything, so every player re-downloads
                  the whole game.
  3. publish      NativeAOT, win-x64, into <out>. The key is built into the exe (RatWar.csproj), so step 2 comes first.
  4. check        the exe, steam_api64.dll, the pack, the GPU preference exports, nothing loose or debug left in.
  5. -SteamContent <dir>   mirror <out> into that folder (robocopy /MIR; *.vdf there is left alone).
  6. -Upload               steamcmd +run_app_build (needs -SteamContent). The Steam login name comes from
                           $env:STEAM_BUILD_USER, else steam_info/secrets/steam_user.txt, else it asks. The VDF is
                           ratwar\build\steam\app_build.vdf filled in (version, folders) unless -AppVdf names one.
                           -SteamMacContent <dir> also uploads the macOS depot (the macOS workflow's RatWar.app,
                           unzipped there); without it the macOS depot is left as it was. -Preview has steamcmd
                           check the mapping without uploading (and keeps the version).

NOTE: the Python game's build mirrors into C:\Steambuilds\Content. Until the C# port replaces it, mirror this build
somewhere else (or to the playtest app's content), or it overwrites the Python game's next upload.

.EXAMPLE
  ratwar\build\Build.ps1                       # build, pack and check into ratwar\build\out
  ratwar\build\Build.ps1 -SteamContent C:\Steambuilds\ContentCSharp
  ratwar\build\Build.ps1 -SteamContent C:\Steambuilds\ContentCSharp -Upload -Preview
  ratwar\build\Build.ps1 -SteamContent C:\Steambuilds\ContentCSharp -SteamMacContent C:\Steambuilds\ContentCSharpMac -Upload
#>
param(
    [string]$Out = "$PSScriptRoot\out",
    # The asset key (made on the first run). The exe gets the same one built in.
    [string]$Key = "$PSScriptRoot\..\..\steam_info\secrets\asset_key.bin",
    [string]$SteamContent,
    [switch]$Upload,
    [switch]$Preview,
    [string]$SteamMacContent,
    [string]$AppVdf,
    [string]$SteamCmd = "C:\steamcmd\steamcmd\steamcmd.exe",
    [string]$SteamUser = $env:STEAM_BUILD_USER
)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path "$PSScriptRoot\..\..").Path          # RatCSharp
$game = "$root\ratwar"

function Step($text) { Write-Host "=== $text ===" -ForegroundColor Cyan }
function Fail($text) { Write-Host "BUILD FAILED: $text" -ForegroundColor Red; exit 1 }
# steam\app_build.vdf with its {TOKENS} filled in, written to out_steam\app_build.vdf (git-ignored).
function Write-AppVdf {
    $steamOut = "$PSScriptRoot\out_steam"
    New-Item -ItemType Directory -Force "$steamOut\output" | Out-Null
    $vdf = [IO.File]::ReadAllText("$PSScriptRoot\steam\app_build.vdf")
    if (-not $SteamMacContent) { $vdf = [regex]::Replace($vdf, '(?s)[ \t]*// mac-begin.*?// mac-end\r?\n', '') }
    $vdf = $vdf.Replace("{DESC}", "RatWar $version (C#)").Replace("{PREVIEW}", $(if ($Preview) { "1" } else { "0" }))
    $vdf = $vdf.Replace("{WIN_CONTENT}", (Resolve-Path $SteamContent).Path).Replace("{OUTPUT}", "$steamOut\output")
    if ($SteamMacContent) { $vdf = $vdf.Replace("{MAC_CONTENT}", (Resolve-Path $SteamMacContent).Path) }
    $path = "$steamOut\app_build.vdf"
    [IO.File]::WriteAllText($path, $vdf, (New-Object Text.UTF8Encoding $false))
    Write-Host "app build: $path$(if (-not $SteamMacContent) { ' (Windows depot only)' })"
    return $path
}
function Run($exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { Fail "$exe exited with $LASTEXITCODE" }
}

if ($Upload -and -not $SteamContent) { Fail "-Upload needs -SteamContent (the folder the app's VDF uploads from)" }
if ($SteamMacContent -and -not (Test-Path "$SteamMacContent\RatWar.app")) { Fail "no RatWar.app in $SteamMacContent" }

# dotnet as env.sh sets it up; vcvarsall (used by NativeAOT to find the linker) calls vswhere by name.
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH;${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

Step "1/6 version"
$versionFile = "$game\src\Rat.Game\Framework\RatFramework.cs"
$source = [IO.File]::ReadAllText($versionFile)
$match = [regex]::Match($source, 'public const string Version = "(\d+)\.(\d+)\.(\d+)";')
if (-not $match.Success) { Fail "no Version in $versionFile" }
$version = "$($match.Groups[1].Value).$($match.Groups[2].Value).$($match.Groups[3].Value)"
if ($Upload -and -not $Preview) {
    $version = "$($match.Groups[1].Value).$($match.Groups[2].Value).$([int]$match.Groups[3].Value + 1)"
    $source = $source.Replace($match.Value, "public const string Version = `"$version`";")
    [IO.File]::WriteAllText($versionFile, $source, (New-Object Text.UTF8Encoding $false))
    Write-Host "$version (raised for the upload)"
} else { Write-Host "$version (unchanged: not uploading)" }

Step "2/6 packing assets"
if (Test-Path $Out) { Get-ChildItem $Out -Exclude assets | Remove-Item -Recurse -Force }
Run dotnet @("run", "--project", "$root\engine\tools\Rat.Packer", "-c", "Release", "--",
    "$game\assets", "$root\engine\content", "$Out\assets", "--key", $Key, "--verify")
$Key = (Resolve-Path $Key).Path

Step "3/6 publishing (NativeAOT)"
Run dotnet @("publish", "$game\src\RatWar", "-c", "Release", "-r", "win-x64", "-o", $Out, "-nologo", "-v", "quiet", "-p:AssetKeyFile=$Key")
Get-ChildItem $Out -Filter *.pdb | Remove-Item -Force       # symbols stay in obj for crash dumps; players don't need them

Step "4/6 checking the build"
foreach ($f in @("RatWar.exe", "steam_api64.dll", "SDL3.dll", "assets\pack.idx")) {
    if (-not (Test-Path "$Out\$f")) { Fail "missing $f" }
}
if (Test-Path "$Out\steam_appid.txt") { Fail "steam_appid.txt must not ship (Steam starts the game with the right app)" }
$loose = Get-ChildItem "$Out\assets" -Directory | Where-Object { $_.Name -ne "pk" }
if ($loose) { Fail "loose asset folders in the build: $($loose.Name -join ', ')" }
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
$dumpbin = Get-ChildItem "$vs\VC\Tools\MSVC\*\bin\Hostx64\x64\dumpbin.exe" | Select-Object -Last 1
if ($dumpbin) {
    $exports = & $dumpbin.FullName -nologo -exports "$Out\RatWar.exe" | Out-String
    foreach ($name in @("NvOptimusEnablement", "AmdPowerXpressRequestHighPerformance")) {
        if ($exports -notmatch $name) { Fail "RatWar.exe doesn't export $name (laptops would use the integrated GPU)" }
    }
} else { Write-Host "dumpbin not found: GPU preference exports not checked" -ForegroundColor Yellow }
$size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("RatWar {0}: {1:N1} MB in {2}" -f $version, $size, $Out)

Step "5/6 mirroring into the Steam content folder"
if (-not $SteamContent) { Write-Host "skipped (no -SteamContent)" }
else {
    robocopy $Out $SteamContent /MIR /XF *.vdf /NFL /NDL /NJH /NJS /NP | Out-Host
    if ($LASTEXITCODE -ge 8) { Fail "robocopy exited with $LASTEXITCODE" }
}

Step "6/6 uploading to Steam"
if (-not $Upload) { Write-Host "skipped (no -Upload)"; exit 0 }
if (-not (Test-Path $SteamCmd)) { Fail "no steamcmd at $SteamCmd" }
if (-not $AppVdf) { $AppVdf = Write-AppVdf }
$userFile = "$root\steam_info\secrets\steam_user.txt"
if (-not $SteamUser -and (Test-Path $userFile)) { $SteamUser = (Get-Content $userFile -TotalCount 1).Trim() }
if (-not $SteamUser) { $SteamUser = Read-Host "Steamworks login" }
Run $SteamCmd @("+login", $SteamUser, "+run_app_build", $AppVdf, "+quit")
if ($Preview) { Write-Host "Preview of RatWar $version done (nothing uploaded)." -ForegroundColor Green }
else { Write-Host "Uploaded RatWar $version. Commit the raised version in RatFramework.cs." -ForegroundColor Green }
