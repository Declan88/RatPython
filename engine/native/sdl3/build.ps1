# Builds the SDL3.dll RatWar ships on Windows: SDL at the commit ppy.SDL3-CS packages (see Rat.Engine.csproj), with
# the patches in this folder applied, compiled with the VS Build Tools (RelWithDebInfo, so a crash offset in the
# NATIVE CRASH log can be looked up in SDL3.pdb). Output: ../win-x64/SDL3.dll and SDL3.pdb, which the build copies over
# the package's SDL3.dll.
#
# When SDL3-CS is updated: set $Commit to the SDL commit its SDL3.dll reports (the "SDL-3.x.y-<hash>" string in the
# DLL), rerun, and drop any patch SDL has since fixed upstream (each patch says what it fixes).
#
#   powershell -File engine/native/sdl3/build.ps1
param([string]$Commit = 'ea7a2dabfd1ab6b0a5720568ffd207f5825e47f1')
$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$src = Join-Path $here 'src'
$build = Join-Path $here 'build'
$out = Join-Path (Split-Path $here) 'win-x64'

# Source at $Commit, pristine.
if (-not (Test-Path (Join-Path $src '.git'))) {
    git init -q $src
    git -C $src remote add origin https://github.com/libsdl-org/SDL.git
}
$have = git -C $src rev-parse --verify -q HEAD 2>$null
if ($have -ne $Commit) {
    git -C $src fetch -q --depth 1 origin $Commit
    if ($LASTEXITCODE -ne 0) { throw "fetching SDL $Commit failed" }
    git -C $src checkout -q -f FETCH_HEAD
}
git -C $src checkout -q -- .
foreach ($patch in Get-ChildItem $here -Filter *.patch | Sort-Object Name) {
    git -C $src apply --whitespace=nowarn $patch.FullName
    if ($LASTEXITCODE -ne 0) { throw "patch $($patch.Name) does not apply to SDL $Commit" }
    Write-Host "applied $($patch.Name)"
}

# MSVC x64 environment from the Build Tools.
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -products '*' -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio Build Tools with the C++ x64 tools not found' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

$configure = "cmake -S `"$src`" -B `"$build`" -G Ninja -DCMAKE_BUILD_TYPE=RelWithDebInfo -DSDL_SHARED=ON -DSDL_STATIC=OFF -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF -DSDL_INSTALL=OFF"
cmd /c "`"$vcvars`" >nul && $configure && cmake --build `"$build`""
if ($LASTEXITCODE -ne 0) { throw 'SDL build failed' }

New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $build 'SDL3.dll'), (Join-Path $build 'SDL3.pdb') $out -Force
Write-Host "SDL3.dll -> $out"
