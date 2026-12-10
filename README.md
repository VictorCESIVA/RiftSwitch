# RiftSwitch

**RiftSwitch** is a free, open-source account manager for **League of Legends and VALORANT** on Windows. Store Riot accounts locally with Windows DPAPI encryption, view competitive ranks, and switch accounts from the app or the system tray.

> **Résumé en français.** RiftSwitch gère vos comptes League of Legends et VALORANT depuis l’application ou la barre système Windows. Il affiche les rangs Solo/Duo et Flex de League et le rang compétitif PC de VALORANT. Vos mots de passe restent chiffrés localement avec votre session Windows (DPAPI).

---

## Features

- **Account switching and game launch.** RiftSwitch signs out of the active session, opens Riot Client for the account’s selected game and enters your credentials through Windows UI Automation and Unicode `SendInput`. If Riot Client displays a **Play** button, click it to start the game. [Riot Client FAQ](https://support.riotgames.com/en-us/riot/client/riot-client-faq)
- **2FA & CAPTCHA Safe**: Never tries to bypass security checks. If Riot prompts for 2FA or a CAPTCHA, RiftSwitch pauses immediately and brings the Riot Client window forward so you can complete verification yourself.
- **Game-close confirmation.** RiftSwitch asks before switching accounts if a League match or the VALORANT game is open.
- **Search, sorting and quick copy.** Filter accounts by game, alias, Riot ID, region or note. Sort by custom order, rank by game, recent use or alias. Copy any saved Riot ID in one click.
- **Windows system tray.** Click the tray icon to search or switch accounts while the game is closed. The League lobby can stay open. Right-click opens the context menu and double-click opens the full window.
- **League of Legends rank and profile sync**
  - **Public OP.GG lookup** (zero API key required) for Solo/Duo rank, Flex rank, LP, W/L, winrate, summoner level, and cached profile icon.
  - **Local LCU Sync** (`lockfile`) whenever League of Legends is running — automatically fills in your Riot ID, level, icon, and live rank.
  - **Optional Riot Games API Key** in Settings if you prefer querying the official Riot API first.
- **VALORANT rank and profile sync.** Public **OP.GG lookup** (zero API key required) for competitive tier, account level, cached player card icon, and one-click OP.GG profile link (requires the VALORANT profile to be public on OP.GG).
- **Bilingual UI & Automatic Updates**: English and Français (auto-detected from Windows or selectable in Settings), plus automatic GitHub Releases updates with SHA-256 verification applied cleanly on next launch (see [CHANGELOG.md](CHANGELOG.md)).

---

## Security & Privacy

- **Local storage with no telemetry.** RiftSwitch enters your Riot username and password in the official Riot Client window. Rank refreshes query public OP.GG profile pages (or the Riot API for League of Legends if you configure your own key).
- **Windows DPAPI encryption.** Account passwords and API keys are encrypted with `DataProtectionScope.CurrentUser` and stored in `%APPDATA%\RiftSwitch\`.
- **Single-Instance & Clean Session Switching**: Clears only Riot's persistent auto-login token file (`RiotGamesPrivateSettings.yaml`) when switching accounts so Riot Client prompts cleanly without wiping your client settings (`RiotClientSettings.yaml`).

---

## Installation & Usage

### Option 1: Download Prebuilt Binary (GitHub Releases)
1. Download `RiftSwitch-win-x64.exe` from the **Releases** page.
2. Run `RiftSwitch-win-x64.exe` (Windows 10 / 11 x64).
3. Click **Add Account** (`Ctrl+N`), select **League of Legends** or **VALORANT**, and enter your Riot credentials. The Riot ID (`Name#TAG`) is optional. Choose a server region for League of Legends.
4. Click **Connect** or choose the account from the system tray. Finish any verification or launch step shown in Riot Client.

### Syncing VALORANT ranks

1. Enter your Riot ID (`Name#TAG`) on your VALORANT account — no region or API key is required.
2. If your VALORANT profile is private on OP.GG, sign in on OP.GG with Riot Sign On once to make it public.
3. Use the account’s refresh button or **F5** to fetch the competitive tier, level, and player card. RiftSwitch keeps the last successful result locally.

### Keyboard Shortcuts & CLI Options
- **Shortcuts**: `Ctrl+F` Search, `Ctrl+N` Add account, `Ctrl+,` Settings, `F5` Refresh ranks, `Esc` Clear search.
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

RiftSwitch is an independent open-source utility and is **not** endorsed by, affiliated with, or sponsored by Riot Games. League of Legends, VALORANT and Riot Games are trademarks or registered trademarks of Riot Games, Inc.

Licensed under the [MIT License](LICENSE).
