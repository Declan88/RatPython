# Publishing a new build

Every release, Windows and Mac. The computer must already be set up (see new_computer.md), with `steam_info\secrets\asset_key.bin` in place.

## How the version works

`Version` in `ratwar/src/Rat.Game/Framework/RatFramework.cs` is currently **0.2.0**. Lobbies only let in players on the same version.

- An upload (`Build.ps1 -Upload`, not `-Preview`) raises the last number first (0.2.0 → 0.2.1) and writes it into RatFramework.cs. **Commit that change afterwards.**
- The Mac build must carry the **same** version as the Windows build, so start it with the version the Windows upload is about to use: the current one plus one.

The last Python version on Steam was 0.1.2, so C# players can never end up in a lobby with someone still on the Python build.

## Folders on this computer

Build.ps1 copies the build into Steam content folders outside the repo. Suggested:

- `C:\Steambuilds\ContentCSharp`: Windows
- `C:\Steambuilds\ContentCSharpMac`: Mac (the unzipped `RatWar.app` goes in here)

Create them once: `New-Item -ItemType Directory -Force C:\Steambuilds\ContentCSharp, C:\Steambuilds\ContentCSharpMac`.

## Steps

### 1. Commit and push

The Mac build is made from what's on GitHub, so push everything first:
```powershell
git add -A; git commit -m "..."; git push
```

### 2. Start the Mac build on GitHub

Work out the next version (current + 1, e.g. `0.2.1`), then either:
- **GitHub** → the repo → **Actions** → **Build macOS** → **Run workflow** → enter `0.2.1` → Run, or
- `gh workflow run build-macos.yml -f version=0.2.1`

It takes about 10 to 20 minutes. If it fails at "Pack the assets", the `ASSET_KEY_B64` secret is missing (new_computer.md step 4).

### 3. Download the Mac build

When it's green, download the artifact `RatWar-0.2.1-macOS-arm64` from the run's page (or `gh run download --name RatWar-0.2.1-macOS-arm64`). Unzip it, and replace what's in the Mac content folder, so the result is:
```
C:\Steambuilds\ContentCSharpMac\RatWar.app\...
```
Any unzip tool is fine. Windows can't keep Mac file permissions or symlinks, but the Python game shipped its Mac build the same way without trouble. The bundle has no symlinks. If you skip the Mac build, leave out `-SteamMacContent` in the next steps. The macOS depot then stays as it was, but Mac players will be on an older version and can't join new lobbies.

### 4. Practice run (uploads nothing)

```powershell
powershell -ExecutionPolicy Bypass -File ratwar\build\Build.ps1 -SteamContent C:\Steambuilds\ContentCSharp -SteamMacContent C:\Steambuilds\ContentCSharpMac -Upload -Preview
```
This builds, checks and copies, then steamcmd logs in and reports what it *would* upload. The version stays the same. Do this every time until an upload has worked once, and whenever something changes.

### 5. The real upload

```powershell
powershell -ExecutionPolicy Bypass -File ratwar\build\Build.ps1 -SteamContent C:\Steambuilds\ContentCSharp -SteamMacContent C:\Steambuilds\ContentCSharpMac -Upload
```
This raises the version (it should match the version you gave the Mac build), builds and uploads. It ends with "Uploaded RatWar 0.2.1".

### 6. Make it live (by hand)

Uploads never go live on their own. On https://partner.steamgames.com:
**RatWar Playtest (5436340)** → **SteamPipe** → **Builds** → find the new build (its description reads "RatWar 0.2.1 (C#)") → set it live on the **default** branch → **Preview Change** → **Set Build Live Now**.

Players get it the next time Steam updates the game. To roll back, set the previous build live again.

### 7. Commit the raised version

```powershell
git add ratwar/src/Rat.Game/Framework/RatFramework.cs; git commit -m "Version 0.2.1"; git push
```

## Windows only (no Mac this time)

```powershell
powershell -ExecutionPolicy Bypass -File ratwar\build\Build.ps1 -SteamContent C:\Steambuilds\ContentCSharp -Upload
```

## When something goes wrong

| Message | Fix |
|---|---|
| `no cl.exe in the Visual Studio Build Tools` | Install the "Desktop development with C++" workload. |
| `RatWar.exe doesn't export NvOptimusEnablement` | Same: the C++ tools are missing or broken. |
| `no steamcmd at C:\steamcmd\steamcmd\steamcmd.exe` | Install steamcmd there, or pass `-SteamCmd <path>`. |
| `-Upload needs -SteamContent` | Add `-SteamContent <folder>`. |
| `no RatWar.app in ...` | The Mac zip wasn't unzipped into that folder, or it landed one folder too deep. |
| steamcmd: login failure or rate limit | Wait a while. Type the Steam Guard code from your phone when asked. |
| The game in Steam says files are missing or encrypted | The exe and the packed files were made with different keys. Rebuild everything with `steam_info\secrets\asset_key.bin`, and make sure the GitHub secret is the same key. |
| Build.ps1 printed "made a new asset key" | The key wasn't in `steam_info\secrets`. **Don't upload that build.** Delete the new key, copy your real one in, and build again. |
| Every player re-downloads the whole game after an update | The asset key changed. Put the old key back for the next build. |
| Mac players: the game won't start | Check that the Steamworks launch option for macOS points at `RatWar.app` (Steamworks → Installation → General). The app is only ad-hoc signed, with no Apple developer ID; if macOS blocks it, proper signing and notarizing needs a paid Apple developer account. |
