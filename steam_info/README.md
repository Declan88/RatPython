# Steam info: start here

Everything needed to build RatWar and publish it to Steam from any computer.

1. **[new_computer.md](new_computer.md)**: set up a computer (once).
2. **[publishing.md](publishing.md)**: put out a new build (every release).

## What git does NOT carry (move these yourself)

| What | Where it lives | Why it matters |
|---|---|---|
| **The asset key**, `ratwar/asset_key.bin` (32 bytes) | Made by the first `Build.ps1` run. Git ignores it on purpose. | It encrypts the packed game files and is built into the exe. **If it's lost, the next build gets a new key, every packed file changes, and every player re-downloads the whole game.** Keep copies in two safe places (a password manager and a USB stick). Never commit it or post it. |
| GitHub secret `ASSET_KEY_B64` | GitHub → repo → Settings → Secrets and variables → Actions | The Mac build reads the key from it. Set it once after the key exists (see new_computer.md). It stays on GitHub, so a new computer doesn't need to set it again. |
| Steamworks login | Your Steam account | steamcmd asks for the password and a Steam Guard code the first time on each computer, then remembers the login. |

As of 2026-12-08, no C# asset key exists yet: no C# build has been packed. The first `Build.ps1` run makes one. Back it up right then. The old Python game's key was deleted with the Python folder. The C# game doesn't use it, so nothing is lost: the first C# upload is a whole new game anyway.

## The IDs

| What | Value | Where it's used |
|---|---|---|
| Main app (RatWar / "Rat King") | **5436290** | `ratwar/steam_appid.txt` (dev runs), `RatFramework.Steam` |
| Playtest app (what players have and what gets uploaded) | **5436340** | `ratwar/build/steam/app_build.vdf` |
| Windows depot (Playtest) | **5436341** | app_build.vdf |
| macOS depot (Playtest) | **5436342** | app_build.vdf |
| Admin Steam ID (chat admin commands) | 76561198283674475 | `ratwar/src/Rat.Game/Chat/ChatCommands.cs` |
| GitHub repo | https://github.com/Declan88/RatPython (branch `master`) | |

Uploads go to the **Playtest** app, the same one the Python game used. The main app (5436290) has no upload setup in this repo. Releasing under the main app later means adding its depot IDs (from Steamworks → SteamPipe → Depots) to a copy of app_build.vdf.

## Where things are in the repo

| File | What it does |
|---|---|
| `ratwar/build/Build.ps1` | The whole Windows release: version bump, pack assets, NativeAOT publish, checks, copy into the Steam content folder, upload with steamcmd. The comment at its top explains every option. |
| `ratwar/build/steam/app_build.vdf` | The Steam upload script template. Build.ps1 fills in the version and folders, and writes the result to `ratwar/build/out_steam/`. |
| `.github/workflows/build-macos.yml` | The Mac build, which runs on GitHub's Macs. It produces a zipped `RatWar.app`. |
| `ratwar/src/Rat.Game/Framework/RatFramework.cs` | `Version = "0.2.0"`. Lobbies only take players on the same version. |
| `engine/native/win-x64/` | The patched `SDL3.dll` (it fixes a D3D12 crash) and `steam_api64.dll`. Both are committed, so there's nothing to build. |
| `engine/native/osx/libsteam_api.dylib` | Steam's library for the Mac build. |
| `RunRatWar.cmd` / `RunEditor.cmd` | Build and run the game or the editor from source. |

## Not tried yet (expect a hiccup the first time)

- **The steamcmd upload of the C# build has never been run.** Build, pack and the published exe were tested, but not the copy into a content folder or the upload. Do a `-Preview` upload first (see publishing.md).
- **The Mac workflow has never run, and the Metal renderer has never run on a real Mac.** The first run also needs the `ASSET_KEY_B64` secret.
- Intel integrated GPUs and older drivers haven't been tried.
