# RiftSwitch

**RiftSwitch** is a lightweight, free, open-source **League of Legends account manager & switcher** for Windows. Store your Riot accounts locally with Windows DPAPI encryption, check their ranks at a glance, and switch accounts or launch League of Legends in one click from the app or the system tray.

> **Version française (résumé)** : RiftSwitch permet de gérer tous vos comptes League of Legends au même endroit, d'afficher leurs rangs (SoloQ/Flex) sans lancer le jeu, et de vous connecter / switcher en 1 clic depuis l'interface ou la barre système Windows. Vos mots de passe restent chiffrés localement avec votre session Windows (DPAPI) — rien ne quitte votre PC.

---

## Features

- **1-Click Account Switch & Launch**: Gracefully signs out of the active Riot Client session, launches Riot Client targeted at League of Legends, fills in your credentials via Windows UI Automation + Unicode `SendInput` (works on AZERTY, QWERTY, and special characters), and launches the game.
- **2FA & CAPTCHA Safe**: Never tries to bypass security checks. If Riot prompts for 2FA or a CAPTCHA, RiftSwitch pauses immediately and brings the Riot Client window forward so you can complete verification yourself.
- **In-Game Safeguard**: Warns you before disconnecting if a League of Legends match (`League of Legends.exe`) is currently active.
- **Smart Sorting, Instant Search & Quick Copy**: Sort accounts by **Custom order**, **Rank (highest)**, **Recently used**, or **Alias (A–Z)**, filter instantly by alias, Riot ID, tag, or region, and copy any account's Riot ID to the clipboard in one click.
- **Live Client Status & System Tray Quick-Switch Popover**: Shows live League Client connection status (`LIVE` / `ACTIVE` / `LAST USED` badges) and minimizes silently to the Windows system tray. Clicking the tray icon opens a sleek bottom-right **Quick-Switch Popover** (with search, active account spotlight, and 1-click switching) whenever League of Legends is not running, automatically closing as soon as LoL launches (right-click opens the context menu, double-click opens the full window). Supports `--minimized` (startup tray mode) and `--data-dir <path>` (isolated storage directory).
- **Hybrid Rank & Profile Sync (No Server Required)**:
  - **Public OP.GG lookup** (zero API key required) for Solo/Duo rank, Flex rank, LP, W/L, winrate, summoner level, and cached profile icon.
  - **Local LCU Sync** (`lockfile`) whenever League of Legends is running — automatically fills in your Riot ID, level, icon, and live rank.
  - **Optional Riot Games API Key** in Settings if you prefer querying the official Riot API first.
- **Bilingual UI & Automatic Updates**: English and Français (auto-detected from Windows or selectable in Settings), plus automatic GitHub Releases updates with SHA-256 verification applied cleanly on next launch (see [CHANGELOG.md](CHANGELOG.md)).

---

## Security & Privacy

- **Zero Telemetry / Zero Cloud**: RiftSwitch runs 100% locally on your machine. Credentials are never transmitted anywhere except typed directly into your official local Riot Client window.
- **Windows DPAPI Encryption**: Account passwords and optional Riot API keys are encrypted using `System.Security.Cryptography.ProtectedData` (`DataProtectionScope.CurrentUser`) and stored in `%APPDATA%\RiftSwitch\`. Encrypted files cannot be decrypted on another PC or by another Windows user.
- **Single-Instance & Clean Session Switching**: Clears only Riot's persistent auto-login token file (`RiotGamesPrivateSettings.yaml`) when switching accounts so Riot Client prompts cleanly without wiping your client settings (`RiotClientSettings.yaml`).

---

## Installation & Usage

### Option 1: Download Prebuilt Binary (GitHub Releases)
1. Download `RiftSwitch-win-x64.exe` from the **Releases** page.
2. Run `RiftSwitch-win-x64.exe` (Windows 10 / 11 x64).
3. Click **Add Account** (`Ctrl+N`) to enter your Riot username, password, optional Riot ID (`Name#TAG`), and region.
4. Click **Connect** (or right-click the system tray icon) to sign in and launch League of Legends.

### Keyboard Shortcuts & CLI Options
- **Shortcuts**: `Ctrl+F` Search, `Ctrl+N` Add account, `Ctrl+,` Settings, `F5` Refresh all ranks, `Esc` Clear search.
- **CLI flags**: `--minimized` (start minimized in the system tray), `--data-dir <path>` (use a custom folder instead of `%APPDATA%\RiftSwitch\`).

> **Note on Administrator Privileges**: Keep both RiftSwitch and Riot Client running at the same privilege level (normal user). Windows UI Automation cannot send input to an elevated window from a non-elevated process.

### Option 2: Build from Source

Prerequisites:
- [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows (`win-x64`)

```powershell
git clone https://github.com/VictorCESIVA/RiftSwitch.git
cd RiftSwitch
dotnet test RiftSwitch.sln -c Release
dotnet run --project src/RiftSwitch/RiftSwitch.csproj -c Release
```

To build a standalone single-file `.exe`:

```powershell
dotnet publish src/RiftSwitch/RiftSwitch.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

---

## Tech Stack

- **C# / .NET 10 (WPF)** with `CommunityToolkit.Mvvm`
- **Windows UI Automation (`System.Windows.Automation`)** & Win32 `SendInput` (`KEYEVENTF_UNICODE`)
- **Windows DPAPI** (`ProtectedData`)
- **xUnit** unit test suite (`tests/RiftSwitch.Tests`)

---

## Legal Disclaimer

RiftSwitch is an independent open-source utility and is **not** endorsed by, affiliated with, or sponsored by Riot Games. League of Legends and Riot Games are trademarks or registered trademarks of Riot Games, Inc.

Licensed under the [MIT License](LICENSE).
