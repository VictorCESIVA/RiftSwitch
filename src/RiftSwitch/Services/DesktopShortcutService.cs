using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using RiftSwitch.Models;

namespace RiftSwitch.Services;

/// <summary>
/// Creates Windows Desktop .lnk shortcuts via pure COM IShellLinkW interop (zero WinForms or WSH dependency).
/// </summary>
public static class DesktopShortcutService
{
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    public static string BuildLaunchArguments(Guid accountId, RiotGame? gameOverride, string? customDataDir)
    {
        var args = $"--launch {accountId:D}";
        if (gameOverride.HasValue)
        {
            var gameArg = gameOverride.Value switch
            {
                RiotGame.LeagueOfLegends => "lol",
                RiotGame.Valorant => "valorant",
                _ => throw new ArgumentOutOfRangeException(nameof(gameOverride))
            };
            args += $" --game {gameArg}";
        }

        if (!string.IsNullOrWhiteSpace(customDataDir))
        {
            // Windows consumes a backslash before a closing quote as an escape.
            var trailingSlashes = customDataDir[customDataDir.TrimEnd('\\').Length..];
            args += $" --data-dir \"{customDataDir}{trailingSlashes}\"";
        }

        return args;
    }

    public static string SanitizeFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? string.Empty).Trim().Where(c => !invalid.Contains(c)).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "Account" : cleaned;
    }

    public static string BuildShortcutFileName(AccountRecord account, RiotGame? gameOverride)
    {
        var safeAlias = SanitizeFileName(account.Alias);
        if (!account.IsMultiGame || !gameOverride.HasValue)
        {
            return $"RiftSwitch - {safeAlias}.lnk";
        }

        var suffix = gameOverride.Value == RiotGame.Valorant ? "VALORANT" : "LoL";
        return $"RiftSwitch - {safeAlias} ({suffix}).lnk";
    }

    public static (bool Success, string PathOrError) CreateDesktopShortcut(
        AccountRecord account,
        RiotGame? gameOverride,
        string? executablePath,
        string? customDataDir = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return (false, "RiftSwitch executable path could not be resolved.");
        }

        var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktopDir))
        {
            return (false, "Desktop directory was not found.");
        }

        var shortcutPath = Path.Combine(desktopDir, BuildShortcutFileName(account, gameOverride));
        var arguments = BuildLaunchArguments(account.Id, gameOverride, customDataDir);
        var workingDir = Path.GetDirectoryName(executablePath) ?? desktopDir;

        var shellLinkType = Type.GetTypeFromCLSID(ClsidShellLink);
        if (shellLinkType is null)
        {
            return (false, "Windows ShellLink COM class is unavailable.");
        }

        object? linkObj = null;
        try
        {
            linkObj = Activator.CreateInstance(shellLinkType);
            if (linkObj is not IShellLinkW link || linkObj is not IPersistFile persistFile)
            {
                return (false, "Failed to initialize Windows ShellLink COM interfaces.");
            }

            link.SetPath(executablePath);
            link.SetArguments(arguments);
            link.SetWorkingDirectory(workingDir);
            link.SetDescription($"Launch {account.Alias} with RiftSwitch");
            link.SetIconLocation(executablePath, 0);

            persistFile.Save(shortcutPath, fRemember: true);
            return (true, shortcutPath);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            if (linkObj is not null && Marshal.IsComObject(linkObj))
            {
                Marshal.ReleaseComObject(linkObj);
            }
        }
    }
}
