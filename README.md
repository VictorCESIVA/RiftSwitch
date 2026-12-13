# RiftSwitch

[Présentation et captures d’écran](https://victorcesiva.github.io/RiftSwitch/) · [Download for Windows](https://github.com/VictorCESIVA/RiftSwitch/releases/latest/download/RiftSwitch-win-x64.exe)

Choose a saved League of Legends or VALORANT account and launch it from Windows or the system tray. RiftSwitch runs on Windows 10 and 11 x64 in English and French.

**En français** — Ajoutez un compte, choisissez le jeu et cliquez sur **Lancer**. Le Riot ID est facultatif pour jouer. Il sert à retrouver vos rangs. **En ligne** indique une correspondance unique avec le joueur du client League. **Dernier utilisé** indique un historique.

## First launch

1. Download `RiftSwitch-win-x64.exe` from [Releases](https://github.com/VictorCESIVA/RiftSwitch/releases). Quit any older copy from the tray first.
2. Select **Add Account**. Choose a game, name the account and enter your Riot login. For League, select the server region.
3. Optionally enter your public Riot ID (`Name#TAG`) for ranks. Your login username and Riot ID serve different purposes.
4. Select **Launch**. Complete verification or click **Play** in [Riot Client](https://support.riotgames.com/en-us/riot/client/riot-client-faq) if prompted.

RiftSwitch reuses a matching Riot session. When changing accounts, it can sign out through Riot Client and fill the sign-in form using Windows UI Automation and Unicode input. Run both apps as a normal Windows user. RiftSwitch asks before closing a running game. Riot manages [remembered verification](https://support.riotgames.com/en-us/riot/account/multi-factor-authentication-how-to-faq/).

## Choosing an account

- **Live** means the League client reported a Riot ID matching exactly one saved League profile. A missing or duplicate ID leaves profiles untouched. **Last used** records history. A pending verification or Play prompt alone does not update it.
- **Search** matches account names, Riot IDs, games, regions and notes. Sort by rank within each game, recent use, name or custom order. Move arrows appear in custom order.
- **Ranks** refresh when saving a profile with a valid Riot ID or choosing Refresh. League shows Solo/Duo and Flex. Hover over the win rate for wins and losses, or the update time for the source. VALORANT shows the PC competitive tier when available.
- **Tray** opens quick switch on click and the full window on double-click. Right-click for the menu. Quick switch is unavailable during a game.

`Ctrl+N` adds an account, `Ctrl+F` focuses search, `Esc` clears it, `F5` refreshes ranks and `Ctrl+,` opens settings.

## Data and updates

Windows encrypts passwords and API keys for the current Windows user with DPAPI. Account names, usernames, Riot IDs, ranks and notes are readable in `%APPDATA%\RiftSwitch`. Cache, updates and logs live in `%LOCALAPPDATA%\RiftSwitch`. Treat account files and backups as private.

League can read the local client and optionally query Riot with your API key. Online lookups use public OP.GG pages for VALORANT and as the default or fallback for League. This sends the Riot ID and, for League, region to OP.GG. [OP.GG’s terms](https://op.gg/lol/policies/agreement) restrict automated collection. Review permission before distributing this integration.

Automatic updates check GitHub Releases and verify SHA-256 before installation. See the [changelog](CHANGELOG.md). Use `--minimized` to start in the tray or `--data-dir <path>` for isolated data.

## Build and test

From a checkout on Windows with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), run

```powershell
$env:RIFTSWITCH_SCREENSHOT_DIR = Join-Path $env:TEMP 'RiftSwitchVisualTests'
dotnet test RiftSwitch.sln -c Release -warnaserror
dotnet publish src/RiftSwitch/RiftSwitch.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

RiftSwitch is independent of Riot Games. League of Legends, VALORANT and Riot Games are trademarks of Riot Games, Inc. [MIT license](LICENSE).
