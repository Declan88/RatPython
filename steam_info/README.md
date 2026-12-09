# Steam info: start here

Everything needed to build RatWar and publish it to Steam from any computer.

1. **[new_computer.md](new_computer.md)**: set up a computer (once).
2. **[publishing.md](publishing.md)**: put out a new build (every release).

## Secrets: the `secrets` folder (copy it by hand)

Everything secret is in **[secrets/](secrets/README.md)**. Git ignores that folder (except its README), so a clone arrives without them. **Copy the whole `steam_info\secrets` folder to the new computer yourself** (USB stick or a private cloud drive), and keep a second copy somewhere safe.

| File | What it is |
|---|---|
| `secrets/asset_key.bin` | **The asset key** (32 bytes, made 2026-12-08). It encrypts the packed game files and is built into the exe. **If it's lost, the next build needs a new key, every packed file changes, and every player re-downloads the whole game.** Never commit it or post it. |
| `secrets/steam_user.txt` | The Steamworks login name `Build.ps1 -Upload` uses. |

Not files, so nothing to copy:

| What | Where it lives |
|---|---|
| GitHub secret `ASSET_KEY_B64` (the Mac build's copy of the key) | On GitHub: repo → Settings → Secrets and variables → Actions. Set it once (new_computer.md step 4). It stays there, so a new computer doesn't set it again. |
| Steam password and Steam Guard | Your Steam account. steamcmd asks for them the first time on each computer, then remembers the login. |
| Steamworks settings (store page, depots, branches, launch options) and tester keys | https://partner.steamgames.com |

The old Python game's key went with the Python folder. The C# game uses its own key, so nothing is lost.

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
