# RiftSwitch

[Site FR / EN et captures d’écran](https://victorcesiva.github.io/RiftSwitch/) · [Download for Windows](https://github.com/VictorCESIVA/RiftSwitch/releases/latest/download/RiftSwitch-win-x64.exe)

Manage and switch between League of Legends and VALORANT accounts in seconds from Windows, the system tray, desktop shortcuts, or the centered Spotlight switcher (`Ctrl+Alt+R`). RiftSwitch runs on Windows 10 and 11 x64 in English and French.

**En français** — Ajoutez vos comptes (individuellement, par lot `username:motdepasse` ou depuis la session Riot active), associez League of Legends et VALORANT sur une même fiche Riot et lancez-les d’un clic ou via `Ctrl+Alt+R`. **En ligne** détecte le compte connecté dans League ou Riot Client / VALORANT.

## First launch

1. Download `RiftSwitch-win-x64.exe` from [Releases](https://github.com/VictorCESIVA/RiftSwitch/releases). Quit any older copy from the tray first.
2. Select **Add Account** (or **Bulk Import** for `username:password` lists, or **Pre-fill from active session**). Choose League of Legends, VALORANT, or both, and pick your default game.
3. Optionally enter your public Riot ID (`Name#TAG`) for ranks, add tags, or pin favorites with `★`.
4. Select **Launch** (or press `Ctrl+Alt+R` anywhere). Complete verification or click **Play** in [Riot Client](https://support.riotgames.com/en-us/riot/client/riot-client-faq) if prompted.

RiftSwitch reuses a matching Riot session. When changing accounts, it signs out cleanly via Riot Client while preserving Riot’s trusted session settings (`RiotGamesPrivateSettings.yaml`), then enters credentials with Windows UI Automation and Unicode input. Run both apps as a normal Windows user. RiftSwitch asks before closing a running game. Riot manages [remembered verification](https://support.riotgames.com/en-us/riot/account/multi-factor-authentication-how-to-faq/).

## Key features

- **Spotlight Quick-Switch (`Ctrl+Alt+R`, configurable)** — Opens centered on the active monitor with instant search focus, `↑`/`↓` navigation, `Enter` launch (`Shift+Enter` for the 2nd game on multi-game accounts), and `Esc` dismiss. Tray click still opens near the taskbar.
- **Multi-game accounts & live detection** — Associate League of Legends and VALORANT with one Riot login, show independent Solo/Flex and VALORANT ranks with discrete `+LP` / `+RR` deltas, and detect **Live** sessions for both League (LCU) and VALORANT / Riot Client.
- **Favorites, filters, tags & drag-and-drop** — Pin favorite accounts on top across every sort mode, filter by game (**All · LoL · VALORANT**) or clickable tags, reorder via drag-and-drop (`Alt+↑`/`Alt+↓` on keyboard), and create Windows desktop `.lnk` shortcuts (`--launch <id> [--game lol|valorant]`) from the `⋯` menu.
- **Streamer Mode (`Ctrl+Shift+H`)** — Hides logins, Riot IDs, notes, profile links and aliases that match a login, Riot ID or in-game name. Custom aliases and ranks stay visible. Check older aliases before streaming, since a label copied from a previous login or Riot ID before this update may look like a custom alias.
- **Main LoL settings sync** — Optionally designate a League account as **Main LoL**: RiftSwitch keeps `PersistedSettings.json` writable on your Main to capture your keybinds automatically, and locks it read-only on other League accounts (with `.bak` backup) so Riot cloud sync won’t overwrite them.
- **Bulk import (`user:pass`) & duplicate alerts** — Paste lists or load `.txt`/`.csv` files (`username:password[:alias[:Name#TAG]]`). The first colon, semicolon or tab sets the separator for each row. If a password contains the separator, use `username:password` and check **Use everything after the first colon**. The input box shows the original text. Windows DPAPI protects passwords on import.

## Data, backups, diagnostics & updates

- Windows encrypts passwords and API keys for the current Windows user with DPAPI (`%APPDATA%\RiftSwitch`). Cache, updates and logs live in `%LOCALAPPDATA%\RiftSwitch`.
- **Portable encrypted backups (`.riftswitch`)** — Export and import accounts (and optionally settings + API key) encrypted with PBKDF2-SHA256 + AES-256-GCM under a master password (`Merge` or `Replace`).
- **Diagnostics** — In **Settings**, scan the client and session, then copy or export a report. It includes app, Windows and .NET versions, installation and process status, session state, hotkey and League sync status, and the total account count. Logs, file paths, shortcut keys and account details stay out of the report.
- Online rank lookups use public OP.GG pages for VALORANT and as the default or fallback for League (or the official Riot API when a key is provided). [OP.GG’s terms](https://op.gg/lol/policies/agreement) restrict automated collection. Review permission before distributing this integration.
- Automatic updates check GitHub Releases and verify SHA-256 before installation. See the [changelog](CHANGELOG.md). CLI flags: `--minimized`, `--data-dir <path>`, `--launch <id-or-alias> [--game lol|valorant]`.

### League settings after an upgrade

Each Main account now has its own local settings file. Older captures have no account ID, so RiftSwitch keeps them untouched and waits for a new capture. Open League on your Main and let RiftSwitch identify it, or use **Capture now** in Settings while the correct configuration is active. A recent VALORANT session cannot select the source for League settings.

If the live file is read-only and its owner is unknown, check your keybindings before using **Capture now**. Turning sync off releases the lock. The data folder's `lol-main-profile` directory keeps the original file in `PersistedSettings.original.bak`. When a later writable file differs from the saved profile, RiftSwitch saves those changes in `PersistedSettings.previous.bak` before replacing it. This second copy holds the latest displaced edits.

## Build and test

From a checkout on Windows with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), run:

```powershell
$env:RIFTSWITCH_SCREENSHOT_DIR = Join-Path $env:TEMP 'RiftSwitchVisualTests'
dotnet test RiftSwitch.sln -c Release -warnaserror
dotnet publish src/RiftSwitch/RiftSwitch.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

Windows CI runs the off-screen WPF tests and exercises the published update helper against a temporary file. For a release, the tag must match the executable’s product version, for example `v1.5.0` for `1.5.0`.

RiftSwitch is independent of Riot Games. League of Legends, VALORANT and Riot Games are trademarks of Riot Games, Inc. [MIT license](LICENSE).
