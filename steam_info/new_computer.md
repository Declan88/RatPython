# Setting up a new computer

Windows 10 or 11, x64. Do this once per computer. Use PowerShell for every command unless a step says otherwise.

## 1. Install the tools

1. **Git**: https://git-scm.com (Git Bash comes with it).
2. **.NET 10 SDK, installed for your user only.** Build.ps1 and the .cmd files look for it at `%LOCALAPPDATA%\Microsoft\dotnet`, so install it there:
   ```powershell
   Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile dotnet-install.ps1
   .\dotnet-install.ps1 -Channel 10.0 -InstallDir "$env:LOCALAPPDATA\Microsoft\dotnet"
   ```
   In Git Bash, run `source env.sh` from the repo folder before any `dotnet` command; it points the shell at that install.
3. **Visual Studio 2022 Build Tools**, with the **"Desktop development with C++"** workload (the MSVC x64 tools and the Windows SDK): https://visualstudio.microsoft.com/downloads/ → "Build Tools for Visual Studio 2022". The release build needs it for three things:
   - NativeAOT links the exe with it.
   - `cl.exe` compiles the GPU-preference code, which makes laptops use the dedicated GPU.
   - Build.ps1 checks that code with `dumpbin`.
4. **The Steam client**, logged in to an account that owns the game, for testing lobbies and Steam features.
5. **steamcmd**: download https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip and unzip it so the file ends up at
   **`C:\steamcmd\steamcmd\steamcmd.exe`**, the path Build.ps1 expects. (Somewhere else works too: pass `-SteamCmd <path>`.)
   Run it once and type `quit`; it updates itself.
6. **GitHub CLI**, `gh` (optional but handy): https://cli.github.com, then `gh auth login`. It sets the key secret and downloads Mac builds.

Only needed if you change these:
- **Shaders** (`.hlsl`): the **Vulkan SDK** (https://vulkan.lunarg.com), for its dxc and spirv-cross. Then run `dotnet run --project engine/tools/Rat.ShaderCompiler -c Release` and commit the `shaders/bin` files it writes. The game build itself only uses the committed compiled shaders.
- **SDL itself**: CMake plus the Build Tools; see the comment at the top of `engine/native/sdl3/build.ps1`.

## 2. Get the code

```powershell
git clone https://github.com/Declan88/RatPython.git C:\RatWar
cd C:\RatWar
.\RunRatWar.cmd        # builds and starts the game from source: a quick check that everything installed
```

Any folder works in place of `C:\RatWar`. The editor starts with `RunEditor.cmd`.

## 3. Put the asset key in place

- **If you already have a key** (from your backup): copy it to `ratwar\asset_key.bin` in the repo folder. It must be the exact same 32-byte file.
- **If no key exists yet**: the first `ratwar\build\Build.ps1` run makes one there. Back it up straight away (README.md says why).

Check it: `(Get-Item ratwar\asset_key.bin).Length` should print `32`.

## 4. Give GitHub the key for Mac builds (once, ever)

Skip this if the secret is already set; it lives on GitHub, not on the computer. Set it again only if the key changes. In Git Bash, from the repo folder:

```bash
base64 -w0 ratwar/asset_key.bin | gh secret set ASSET_KEY_B64
```

Without `gh`: go to GitHub → the repo → Settings → Secrets and variables → Actions → New repository secret. Name it `ASSET_KEY_B64` and paste the output of `base64 -w0 ratwar/asset_key.bin` as the value.

## 5. Optional: save your Steam login name

So Build.ps1 doesn't ask for it every time:

```powershell
[Environment]::SetEnvironmentVariable("STEAM_BUILD_USER", "<your Steamworks login>", "User")
```

Never put the password anywhere. The first upload on a new computer asks for it and a Steam Guard code in the terminal; steamcmd remembers you after that.

## 6. Check it all works without uploading

```powershell
cd C:\RatWar
powershell -ExecutionPolicy Bypass -File ratwar\build\Build.ps1
```

This runs all four checks and puts a playable build in `ratwar\build\out`. Start `ratwar\build\out\RatWar.exe` with Steam running.
