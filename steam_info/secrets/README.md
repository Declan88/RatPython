# steam_info/secrets

**Git ignores everything in this folder except this README.** The files here never go to GitHub, so they don't arrive with a clone. Copy the whole folder to the new computer yourself (USB stick, or a cloud drive only you can open), and keep a second copy somewhere safe.

| File | What it is | Used by |
|---|---|---|
| `asset_key.bin` | **The asset key**: 32 random bytes that encrypt the game's packed files. It's built into every RatWar.exe. **Losing it means every player re-downloads the whole game on the next update.** Made 2026-12-08. | `ratwar/build/Build.ps1`, and `RatWar.csproj` (which builds it into the exe). The Mac build gets it from the GitHub secret `ASSET_KEY_B64` instead. |
| `steam_user.txt` | The Steamworks login name that uploads builds (one line). | `Build.ps1 -Upload`, when `STEAM_BUILD_USER` isn't set |

Check the key arrived intact: in PowerShell, `(Get-Item steam_info\secrets\asset_key.bin).Length` should print `32`. A different number means the copy is damaged; use your other backup.

Other things you can keep here, since nothing in this folder is committed:
- `steam_password.txt`, or your Steam Guard backup codes. Better in a password manager; nothing reads them, and steamcmd asks for the password when it needs it.
- Anything else secret you need for releases.

Never move these files anywhere else in the repo. Git ignores only this folder and files named `asset_key.bin`.
