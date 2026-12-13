using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using RiftSwitch.Models;
using RiftSwitch.Storage;

namespace RiftSwitch.Services;

public enum LoginOutcome
{
    Success,
    ManualVerificationRequired,
    InvalidCredentials,
    RiotPathMissing,
    ElevatedPermissionError,
    FocusLost,
    Timeout,
    Cancelled,
    Error,
    RiotClientActionRequired,
    GameStillRunning,
    RiotSignOutRequired
}

public sealed record LoginResult(LoginOutcome Outcome, string? Detail = null);

public enum SwitchStage
{
    ClosingSession,
    LaunchingRiot,
    WaitingForLoginFields,
    TypingCredentials,
    WaitingForGame
}

internal sealed record EditFieldCandidate(
    int Index,
    string Name,
    string AutomationId,
    string HelpText,
    bool IsPassword,
    bool IsEnabled,
    bool IsOffscreen,
    double Left,
    double Top,
    double Width,
    double Height);

/// <summary>
/// Handles clean Riot Client sign-out, launching the selected game, and UIA-driven credential input
/// across both modern Electron ("Riot Client") and legacy CEF ("RiotClientUx") clients.
/// Never attempts to solve or bypass 2FA or CAPTCHAs; pauses and hands control to the user when detected.
/// </summary>
public sealed class RiotClientAutomationService
{
    private const string LeagueMatchProcessName = "League of Legends";
    private const string ValorantBootstrapProcessName = "VALORANT";
    private const string ValorantProcessName = "VALORANT-Win64-Shipping";

    private sealed class FocusLostDuringInputException : Exception;

    private readonly AppPaths _paths;

    public RiotClientAutomationService(AppPaths? paths = null)
    {
        _paths = paths ?? new AppPaths();
    }

    internal static readonly string[] RiotClientUiProcesses =
    [
        "Riot Client",
        "RiotClientUx"
    ];

    internal static readonly string[] ProcessesToClose =
    [
        LeagueMatchProcessName,
        ValorantProcessName,
        ValorantBootstrapProcessName,
        "LeagueClient",
        "LeagueClientUx",
        "LeagueClientUxRender",
        "Riot Client",
        "RiotClientUx",
        "RiotClientUxRender",
        "RiotClientServices",
        "RiotClientCrashHandler"
    ];

    private static readonly string[] InvalidCredentialHints =
    [
        "username or password may be incorrect",
        "incorrect",
        "invalid credentials",
        "nom d'utilisateur ou mot de passe",
        "identifiants incorrects",
        "identifiant ou mot de passe"
    ];

    private static readonly string[] ManualChallengeHints =
    [
        "verification code",
        "two-factor",
        "2fa",
        "authenticator",
        "enter the code",
        "code de vérification",
        "authentification à deux facteurs",
        "captcha",
        "hcaptcha",
        "verify you are human"
    ];

    private static readonly string[] SubmitExcludeHints =
    [
        "can't",
        "cannot",
        "forgot",
        "help",
        "create",
        "impossible",
        "oubli",
        "créer",
        "aide",
        "trouble",
        "google",
        "facebook",
        "apple",
        "xbox",
        "playstation",
        "qr"
    ];

    public bool IsGameMatchRunning() =>
        Win32InputHelper.IsAnyProcessRunning(LeagueMatchProcessName, ValorantProcessName, ValorantBootstrapProcessName);

    public async Task<LoginResult> SwitchAndLaunchGameAsync(
        RiotGame game,
        string riotClientServicesPath,
        string username,
        string password,
        IProgress<SwitchStage>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(riotClientServicesPath) || !File.Exists(riotClientServicesPath))
        {
            return new LoginResult(LoginOutcome.RiotPathMissing);
        }

        InitDiagLog();
        WriteDiagLog($"Starting {game} switch flow via '{riotClientServicesPath}'.");

        try
        {
            var startInfo = CreateRiotClientStartInfo(game, riotClientServicesPath);
            var login = await OpenRiotLoginAsync(riotClientServicesPath, progress, cancellationToken);
            if (login.SignedInUsername is not null && !IsSignedInAs(login.SignedInUsername, username))
            {
                progress?.Report(SwitchStage.ClosingSession);
                using var signOut = await TrySendRiotClientRequestAsync(HttpMethod.Delete, "/rso-auth/v1/session", cancellationToken);
                if (signOut is not { IsSuccessStatusCode: true })
                {
                    return new LoginResult(LoginOutcome.RiotSignOutRequired);
                }

                await TerminateRiotProcessesAsync(cancellationToken);
                if (IsGameMatchRunning())
                {
                    return new LoginResult(LoginOutcome.GameStillRunning);
                }

                login = await OpenRiotLoginAsync(riotClientServicesPath, progress, cancellationToken);
            }

            var reuseSession = IsSignedInAs(login.SignedInUsername, username);
            if (!reuseSession)
            {
                if (login.ManualVerification)
                {
                    return new LoginResult(LoginOutcome.ManualVerificationRequired);
                }

                if (login.ElevationBlocked)
                {
                    return new LoginResult(LoginOutcome.ElevatedPermissionError);
                }

                if (login.UsernameBox is null || login.PasswordBox is null)
                {
                    return login.ResolvedWindow == IntPtr.Zero && login.SignedInUsername is null
                        ? new LoginResult(LoginOutcome.Timeout, "Riot Client window did not appear in time.")
                        : new LoginResult(LoginOutcome.RiotSignOutRequired);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(SwitchStage.LaunchingRiot);
            Process.Start(startInfo)?.Dispose();

            if (!reuseSession)
            {
                progress?.Report(SwitchStage.WaitingForLoginFields);
            }

            var hwnd = await WaitForRiotClientWindowAsync(game, TimeSpan.FromSeconds(30), cancellationToken);
            if (hwnd == IntPtr.Zero)
            {
                if (IsGameStarted(game))
                {
                    return reuseSession || IsSignedInAs(await GetSignedInUsernameAsync(cancellationToken), username)
                        ? new LoginResult(LoginOutcome.Success)
                        : new LoginResult(LoginOutcome.RiotSignOutRequired);
                }

                WriteDiagLog("Timeout waiting for visible Riot Client window.");
                return new LoginResult(LoginOutcome.Timeout, "Riot Client window did not appear in time.");
            }

            if (reuseSession)
            {
                WriteDiagLog("Launching with the selected account's existing Riot Client session.");
                Win32InputHelper.BringWindowToFront(hwnd);
                return new LoginResult(LoginOutcome.RiotClientActionRequired);
            }

            WriteDiagLog($"Detected Riot Client window HWND=0x{hwnd.ToInt64():X} Class='{Win32InputHelper.GetWindowClass(hwnd)}' Title='{Win32InputHelper.GetWindowTitle(hwnd)}'.");

            var fields = await WaitForLoginFieldsAsync(game, hwnd, TimeSpan.FromSeconds(25), cancellationToken);
            if (fields.ElevationBlocked)
            {
                WriteDiagLog("Blocked by UIA elevation mismatch (Run as Administrator).");
                return new LoginResult(LoginOutcome.ElevatedPermissionError);
            }

            if (fields.GameAlreadyStarted)
            {
                return IsSignedInAs(await GetSignedInUsernameAsync(cancellationToken), username)
                    ? new LoginResult(LoginOutcome.Success)
                    : new LoginResult(LoginOutcome.RiotSignOutRequired);
            }

            if (fields.UsernameBox is null || fields.PasswordBox is null)
            {
                WriteDiagLog("Timeout waiting for UIA credential input fields.");
                return new LoginResult(LoginOutcome.Timeout, "Riot Client login fields were not detected.");
            }

            hwnd = fields.ResolvedWindow != IntPtr.Zero ? fields.ResolvedWindow : hwnd;

            // Small settle delay for Electron/React event handlers.
            await Task.Delay(300, cancellationToken);

            progress?.Report(SwitchStage.TypingCredentials);
            await FillAndSubmitAsync(hwnd, fields.UsernameBox, fields.PasswordBox, username, password, cancellationToken);

            progress?.Report(SwitchStage.WaitingForGame);
            var outcome = await MonitorPostSubmitAsync(game, hwnd, TimeSpan.FromSeconds(25), cancellationToken);
            WriteDiagLog($"Post-submit outcome: {outcome.Outcome} ({outcome.Detail ?? "ok"}).");
            return outcome;
        }
        catch (FocusLostDuringInputException)
        {
            WriteDiagLog("Aborted credential typing: Riot Client window lost foreground focus.");
            return new LoginResult(LoginOutcome.FocusLost);
        }
        catch (OperationCanceledException)
        {
            WriteDiagLog("Switch cancelled by user.");
            return new LoginResult(LoginOutcome.Cancelled);
        }
        catch (UnauthorizedAccessException)
        {
            WriteDiagLog("UnauthorizedAccessException (elevated Riot Client).");
            return new LoginResult(LoginOutcome.ElevatedPermissionError);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            WriteDiagLog("Win32 access denied (elevated Riot Client).");
            return new LoginResult(LoginOutcome.ElevatedPermissionError);
        }
        catch (Exception ex)
        {
            WriteDiagLog($"Unhandled automation exception: {ex.GetType().Name}: {ex.Message}");
            return new LoginResult(LoginOutcome.Error, ex.Message);
        }
    }

    internal static (int? UsernameIndex, int? PasswordIndex) SelectCredentialCandidateIndices(
        IReadOnlyList<EditFieldCandidate> candidates,
        double windowLeft,
        double windowTop,
        double windowRight,
        double windowBottom)
    {
        var eligible = new List<EditFieldCandidate>();
        foreach (var c in candidates)
        {
            if (!c.IsEnabled)
            {
                continue;
            }

            var hasValidBounds =
                !double.IsNaN(c.Width) && !double.IsInfinity(c.Width) &&
                !double.IsNaN(c.Height) && !double.IsInfinity(c.Height) &&
                c.Width >= 20 && c.Height >= 10;

            var centerX = c.Left + c.Width / 2.0;
            var centerY = c.Top + c.Height / 2.0;
            var centerInWindow = hasValidBounds &&
                                 centerX >= windowLeft && centerX <= windowRight &&
                                 centerY >= windowTop && centerY <= windowBottom;

            if (!c.IsOffscreen || centerInWindow)
            {
                eligible.Add(c);
            }
        }

        if (eligible.Count == 0)
        {
            return (null, null);
        }

        var passwordCandidate = eligible.FirstOrDefault(c => c.IsPassword)
            ?? eligible.FirstOrDefault(c =>
            {
                var label = $"{c.Name} {c.AutomationId} {c.HelpText}".ToLowerInvariant();
                return label.Contains("password") || label.Contains("mot de passe") || label.Contains("mdp");
            });

        var usernameCandidate = eligible
            .Where(c => passwordCandidate is null || c.Index != passwordCandidate.Index)
            .FirstOrDefault(c =>
            {
                var label = $"{c.Name} {c.AutomationId} {c.HelpText}".ToLowerInvariant();
                return label.Contains("username") ||
                       label.Contains("user") ||
                       label.Contains("identifiant") ||
                       label.Contains("nom d'utilisateur") ||
                       label.Contains("compte") ||
                       label.Contains("login");
            });

        var orderedByTop = eligible
            .OrderBy(c => double.IsNaN(c.Top) || double.IsInfinity(c.Top) ? double.MaxValue : c.Top)
            .ThenBy(c => c.Index)
            .ToList();

        if (usernameCandidate is null)
        {
            usernameCandidate = orderedByTop.FirstOrDefault(c => passwordCandidate is null || c.Index != passwordCandidate.Index);
        }

        if (passwordCandidate is null && orderedByTop.Count >= 2)
        {
            usernameCandidate ??= orderedByTop[0];
            passwordCandidate = orderedByTop.FirstOrDefault(c => c.Index != usernameCandidate.Index);
        }

        return (usernameCandidate?.Index, passwordCandidate?.Index);
    }

    private static async Task<HttpResponseMessage?> TrySendRiotClientRequestAsync(
        HttpMethod method, string endpoint, CancellationToken cancellationToken)
    {
        var lockfilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Riot Games",
            "Riot Client",
            "Config",
            "lockfile");

        if (!File.Exists(lockfilePath))
        {
            return null;
        }

        try
        {
            string content;
            using (var fs = new FileStream(lockfilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
            {
                content = await reader.ReadToEndAsync(cancellationToken);
            }

            var parts = content.Trim().Split(':');
            if (parts.Length != 5 || !int.TryParse(parts[2], out var port) || port is <= 0 or > 65535 ||
                !string.Equals(parts[4], "https", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            using var handler = new HttpClientHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (req, cert, _, _) =>
                    Win32InputHelper.IsTrustedRiotLoopbackCertificate(req.RequestUri, cert)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
            using var request = new HttpRequestMessage(method, $"https://127.0.0.1:{port}{endpoint}");
            var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{parts[3]}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
            return await client.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException ||
                                   ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<string?> GetSignedInUsernameAsync(CancellationToken cancellationToken)
    {
        using var response = await TrySendRiotClientRequestAsync(
            HttpMethod.Get, "/riot-client-auth/v1/userinfo", cancellationToken);
        return response is { IsSuccessStatusCode: true }
            ? ReadSignedInUsername(await response.Content.ReadAsStringAsync(cancellationToken))
            : null;
    }

    internal static string? ReadSignedInUsername(string json)
    {
        try
        {
            using var info = JsonDocument.Parse(json);
            if (info.RootElement.ValueKind == JsonValueKind.Object &&
                info.RootElement.TryGetProperty("preferred_username", out var name) &&
                name.ValueKind == JsonValueKind.String && name.GetString() is { } username &&
                !string.IsNullOrWhiteSpace(username))
            {
                return username;
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool IsSignedInAs(string? signedInUsername, string username) =>
        !string.IsNullOrWhiteSpace(signedInUsername) &&
        string.Equals(signedInUsername, username, StringComparison.OrdinalIgnoreCase);

    private static async Task TerminateRiotProcessesAsync(CancellationToken cancellationToken)
    {
        var targets = ProcessesToClose
            .SelectMany(Process.GetProcessesByName)
            .ToList();

        foreach (var proc in targets)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Process may have exited concurrently.
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Win32InputHelper.IsAnyProcessRunning(ProcessesToClose))
            {
                break;
            }
            await Task.Delay(150, cancellationToken);
        }

        foreach (var proc in targets)
        {
            proc.Dispose();
        }

        await Task.Delay(300, cancellationToken);
    }

    private Task<LoginFieldsResult> OpenRiotLoginAsync(
        string riotClientServicesPath, IProgress<SwitchStage>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(SwitchStage.LaunchingRiot);
        // Let Riot restore its own session before requesting a game for the selected account.
        Process.Start(new ProcessStartInfo(riotClientServicesPath) { UseShellExecute = true })?.Dispose();
        progress?.Report(SwitchStage.WaitingForLoginFields);
        return WaitForLoginFieldsAsync(null, IntPtr.Zero, TimeSpan.FromSeconds(30), cancellationToken);
    }

    internal static ProcessStartInfo CreateRiotClientStartInfo(RiotGame game, string riotClientServicesPath)
    {
        var product = game switch
        {
            RiotGame.LeagueOfLegends => "league_of_legends",
            RiotGame.Valorant => "valorant",
            _ => throw new ArgumentOutOfRangeException(nameof(game))
        };

        return new ProcessStartInfo
        {
            FileName = riotClientServicesPath,
            Arguments = $"--launch-product={product} --launch-patchline=live",
            UseShellExecute = true
        };
    }

    private static async Task<IntPtr> WaitForRiotClientWindowAsync(
        RiotGame game,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsGameStarted(game))
            {
                return IntPtr.Zero;
            }

            var hwnd = Win32InputHelper.FindVisibleWindowForProcesses(RiotClientUiProcesses, "Riot Client");
            if (hwnd != IntPtr.Zero)
            {
                return hwnd;
            }

            await Task.Delay(250, cancellationToken);
        }

        return IntPtr.Zero;
    }

    private sealed record LoginFieldsResult(
        IntPtr ResolvedWindow,
        AutomationElement? UsernameBox,
        AutomationElement? PasswordBox,
        bool ElevationBlocked,
        bool GameAlreadyStarted,
        string? SignedInUsername = null,
        bool ManualVerification = false);

    private async Task<LoginFieldsResult> WaitForLoginFieldsAsync(
        RiotGame? game,
        IntPtr hwnd,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (hwnd != IntPtr.Zero)
        {
            Win32InputHelper.BringWindowToFront(hwnd);
        }

        var deadline = DateTime.UtcNow + timeout;
        var attempt = 0;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (game is { } selectedGame && IsGameStarted(selectedGame))
            {
                return new LoginFieldsResult(hwnd, null, null, false, true);
            }

            if (game is null && await GetSignedInUsernameAsync(cancellationToken) is { } signedInUsername)
            {
                return new LoginFieldsResult(hwnd, null, null, false, false, SignedInUsername: signedInUsername);
            }

            var liveHwnd = Win32InputHelper.FindVisibleWindowForProcesses(RiotClientUiProcesses, "Riot Client");
            if (liveHwnd != IntPtr.Zero)
            {
                if (hwnd == IntPtr.Zero)
                {
                    Win32InputHelper.BringWindowToFront(liveHwnd);
                }
                hwnd = liveHwnd;
            }

            if (hwnd == IntPtr.Zero)
            {
                await Task.Delay(450, cancellationToken);
                continue;
            }

            if (attempt == 0 || attempt % 4 == 0)
            {
                Win32InputHelper.WakeChromiumAccessibility(hwnd);
            }

            attempt++;

            try
            {
                var (userBox, passBox, totalEditsSeen) = FindCredentialInputsForWindow(hwnd);
                if (attempt == 1 || attempt % 6 == 0 || (userBox is not null && passBox is not null))
                {
                    WriteDiagLog($"UIA poll #{attempt}: Edit count={totalEditsSeen}, userFound={userBox is not null}, passFound={passBox is not null}.");
                }

                if (userBox is not null && passBox is not null)
                {
                    return new LoginFieldsResult(hwnd, userBox, passBox, false, false);
                }

                if (game is null && AutomationElement.FromHandle(hwnd) is { } root &&
                    ContainsAny(CollectVisibleText(root), ManualChallengeHints))
                {
                    Win32InputHelper.BringWindowToFront(hwnd);
                    return new LoginFieldsResult(hwnd, null, null, false, false, ManualVerification: true);
                }
            }
            catch (UnauthorizedAccessException)
            {
                return new LoginFieldsResult(hwnd, null, null, true, false);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                return new LoginFieldsResult(hwnd, null, null, true, false);
            }
            catch
            {
                // UIA tree may still be initializing inside Electron/Chromium.
            }

            await Task.Delay(400, cancellationToken);
        }

        return new LoginFieldsResult(hwnd, null, null, false, false);
    }

    private static (AutomationElement? UsernameBox, AutomationElement? PasswordBox, int TotalEdits) FindCredentialInputsForWindow(IntPtr hwnd)
    {
        var roots = new List<AutomationElement>();
        var mainRoot = AutomationElement.FromHandle(hwnd);
        if (mainRoot is not null)
        {
            roots.Add(mainRoot);
        }

        foreach (var childHwnd in Win32InputHelper.GetChildWindows(hwnd))
        {
            try
            {
                var childRoot = AutomationElement.FromHandle(childHwnd);
                if (childRoot is not null)
                {
                    roots.Add(childRoot);
                }
            }
            catch
            {
                // Ignore transient child windows.
            }
        }

        var winLeft = double.NegativeInfinity;
        var winTop = double.NegativeInfinity;
        var winRight = double.PositiveInfinity;
        var winBottom = double.PositiveInfinity;
        if (Win32InputHelper.TryGetWindowRect(hwnd, out var winRect))
        {
            winLeft = winRect.Left;
            winTop = winRect.Top;
            winRight = winRect.Right;
            winBottom = winRect.Bottom;
        }

        var totalEditsSeen = 0;
        foreach (var root in roots)
        {
            var (userBox, passBox, count) = FindCredentialInputs(root, winLeft, winTop, winRight, winBottom);
            totalEditsSeen = Math.Max(totalEditsSeen, count);
            if (userBox is not null && passBox is not null)
            {
                return (userBox, passBox, totalEditsSeen);
            }
        }

        return (null, null, totalEditsSeen);
    }

    private static (AutomationElement? UsernameBox, AutomationElement? PasswordBox, int TotalEdits) FindCredentialInputs(
        AutomationElement root,
        double winLeft,
        double winTop,
        double winRight,
        double winBottom)
    {
        var edits = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        var elements = new List<AutomationElement>();
        var candidates = new List<EditFieldCandidate>();

        foreach (AutomationElement edit in edits)
        {
            try
            {
                var current = edit.Current;
                var rect = current.BoundingRectangle;
                var idx = elements.Count;
                elements.Add(edit);
                candidates.Add(new EditFieldCandidate(
                    idx,
                    current.Name ?? string.Empty,
                    current.AutomationId ?? string.Empty,
                    current.HelpText ?? string.Empty,
                    current.IsPassword,
                    current.IsEnabled,
                    current.IsOffscreen,
                    rect.Left,
                    rect.Top,
                    rect.Width,
                    rect.Height));
            }
            catch
            {
                // Ignore stale elements during Electron/React re-render.
            }
        }

        var (userIdx, passIdx) = SelectCredentialCandidateIndices(candidates, winLeft, winTop, winRight, winBottom);
        var userBox = userIdx.HasValue ? elements[userIdx.Value] : null;
        var passBox = passIdx.HasValue ? elements[passIdx.Value] : null;
        return (userBox, passBox, elements.Count);
    }

    private static async Task FillAndSubmitAsync(
        IntPtr hwnd,
        AutomationElement usernameBox,
        AutomationElement passwordBox,
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        try
        {
            await FocusElementWithRetryAsync(hwnd, usernameBox, cancellationToken);
        }
        catch (ElementNotAvailableException)
        {
            var (freshUser, freshPass, _) = FindCredentialInputsForWindow(hwnd);
            if (freshUser is not null)
            {
                usernameBox = freshUser;
                passwordBox = freshPass ?? passwordBox;
                await FocusElementWithRetryAsync(hwnd, usernameBox, cancellationToken);
            }
        }

        await EnsureForegroundAndTypeFieldAsync(hwnd, usernameBox, username, cancellationToken);
        await Task.Delay(140, cancellationToken);

        // Re-resolve password input in case React re-rendered the DOM after typing username.
        var (_, freshPassBox, _) = FindCredentialInputsForWindow(hwnd);
        if (freshPassBox is not null)
        {
            passwordBox = freshPassBox;
        }

        await EnsureForegroundAndTypeFieldAsync(hwnd, passwordBox, password, cancellationToken);
        await Task.Delay(200, cancellationToken);

        if (!TryClickSubmitButton(hwnd))
        {
            EnsureTargetStillForegroundOrThrow(hwnd, Win32InputHelper.IsWindowOrChildForeground);
            Win32InputHelper.SendVirtualKey(Win32InputHelper.VkReturn);
        }
    }

    private static async Task EnsureForegroundAndTypeFieldAsync(
        IntPtr hwnd,
        AutomationElement fieldElement,
        string secretOrText,
        CancellationToken cancellationToken)
    {
        await FocusElementWithRetryAsync(hwnd, fieldElement, cancellationToken);

        if (!Win32InputHelper.IsWindowOrChildForeground(hwnd))
        {
            await FocusElementWithRetryAsync(hwnd, fieldElement, cancellationToken);
        }

        EnsureTargetStillForegroundOrThrow(hwnd, Win32InputHelper.IsWindowOrChildForeground);
        Win32InputHelper.SendKeyComboCtrlA();
        await Task.Delay(50, cancellationToken);

        EnsureTargetStillForegroundOrThrow(hwnd, Win32InputHelper.IsWindowOrChildForeground);
        Win32InputHelper.SendVirtualKey(Win32InputHelper.VkBack);
        await Task.Delay(50, cancellationToken);

        // Synchronous check on the exact line before SendUnicodeText: zero async gap where focus can be stolen.
        EnsureTargetStillForegroundOrThrow(hwnd, Win32InputHelper.IsWindowOrChildForeground);
        Win32InputHelper.SendUnicodeText(secretOrText);
    }

    internal static void EnsureTargetStillForegroundOrThrow(IntPtr hwnd, Func<IntPtr, bool> isForegroundPredicate)
    {
        if (!isForegroundPredicate(hwnd))
        {
            throw new FocusLostDuringInputException();
        }
    }

    private static async Task FocusElementWithRetryAsync(
        IntPtr hwnd,
        AutomationElement element,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Win32InputHelper.BringWindowToFront(hwnd);
            await Task.Delay(80, cancellationToken);

            try
            {
                element.SetFocus();
            }
            catch (ElementNotAvailableException)
            {
                throw;
            }
            catch
            {
                // Retry or fall back to physical click below.
            }

            await Task.Delay(70, cancellationToken);

            // In Electron/Chromium, physical click ensures React/DOM focus & cursor placement.
            TryClickElementCenterIfInsideWindow(hwnd, element);
            await Task.Delay(70, cancellationToken);

            try
            {
                if (element.Current.HasKeyboardFocus)
                {
                    return;
                }
            }
            catch
            {
                // Ignore transient UIA property read errors.
            }
        }
    }

    private static bool TryClickElementCenterIfInsideWindow(IntPtr hwnd, AutomationElement element)
    {
        try
        {
            var rect = element.Current.BoundingRectangle;
            if (rect == Rect.Empty ||
                double.IsNaN(rect.Width) || double.IsInfinity(rect.Width) ||
                rect.Width < 16 || rect.Height < 10)
            {
                return false;
            }

            var cx = (int)Math.Round(rect.Left + rect.Width / 2.0);
            var cy = (int)Math.Round(rect.Top + rect.Height / 2.0);

            if (Win32InputHelper.TryGetWindowRect(hwnd, out var winRect))
            {
                if (cx <= winRect.Left || cx >= winRect.Right || cy <= winRect.Top || cy >= winRect.Bottom)
                {
                    return false;
                }
            }

            Win32InputHelper.ClickScreenPoint(cx, cy);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryClickSubmitButton(IntPtr hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is null)
            {
                return false;
            }

            var buttons = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (AutomationElement button in buttons)
            {
                try
                {
                    var current = button.Current;
                    if (!current.IsEnabled || current.IsOffscreen)
                    {
                        continue;
                    }

                    var label = $"{current.Name} {current.AutomationId}".ToLowerInvariant();
                    if (ContainsAny(label, SubmitExcludeHints))
                    {
                        continue;
                    }

                    var isSignIn = label.Contains("sign in") ||
                                   label.Contains("log in") ||
                                   label.Contains("submit") ||
                                   label.Contains("connexion") ||
                                   label.Contains("se connecter");

                    if (!isSignIn)
                    {
                        continue;
                    }

                    if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var patternObj))
                    {
                        ((InvokePattern)patternObj).Invoke();
                        return true;
                    }

                    if (TryClickElementCenterIfInsideWindow(hwnd, button))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Skip transient element.
                }
            }
        }
        catch
        {
            // Fall back to Enter key.
        }

        return false;
    }

    private static async Task<LoginResult> MonitorPostSubmitAsync(
        RiotGame game,
        IntPtr hwnd,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        DateTime? missingPasswordSince = null;
        DateTime? riotUiClosedSince = null;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsGameStarted(game))
            {
                return new LoginResult(LoginOutcome.Success);
            }

            if (!Win32InputHelper.IsAnyProcessRunning(RiotClientUiProcesses))
            {
                riotUiClosedSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - riotUiClosedSince.Value >= TimeSpan.FromSeconds(3))
                {
                    return IsGameStarted(game)
                        ? new LoginResult(LoginOutcome.Success)
                        : new LoginResult(LoginOutcome.Timeout, "Riot Client closed before the selected game launched.");
                }
            }
            else
            {
                riotUiClosedSince = null;
            }

            var liveHwnd = Win32InputHelper.FindVisibleWindowForProcesses(RiotClientUiProcesses, "Riot Client");
            if (liveHwnd != IntPtr.Zero)
            {
                hwnd = liveHwnd;
            }

            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root is not null)
                {
                    var (_, passBox, _) = FindCredentialInputsForWindow(hwnd);
                    var visibleText = CollectVisibleText(root);

                    if (ContainsAny(visibleText, InvalidCredentialHints))
                    {
                        return new LoginResult(LoginOutcome.InvalidCredentials);
                    }

                    if (ContainsAny(visibleText, ManualChallengeHints))
                    {
                        await Task.Delay(900, cancellationToken);
                        if (IsGameStarted(game))
                        {
                            return new LoginResult(LoginOutcome.Success);
                        }

                        Win32InputHelper.BringWindowToFront(hwnd);
                        return new LoginResult(LoginOutcome.ManualVerificationRequired);
                    }

                    if (passBox is null)
                    {
                        missingPasswordSince ??= DateTime.UtcNow;
                        if (DateTime.UtcNow - missingPasswordSince.Value >= TimeSpan.FromSeconds(4.5))
                        {
                            if (IsGameStarted(game))
                            {
                                return new LoginResult(LoginOutcome.Success);
                            }

                            var refreshedText = CollectVisibleText(root);
                            if (ContainsAny(refreshedText, InvalidCredentialHints))
                            {
                                return new LoginResult(LoginOutcome.InvalidCredentials);
                            }

                            Win32InputHelper.BringWindowToFront(hwnd);
                            return new LoginResult(LoginOutcome.RiotClientActionRequired);
                        }
                    }
                    else
                    {
                        missingPasswordSince = null;
                    }
                }
            }
            catch
            {
                // Window might be closing while handing off to the game.
            }

            await Task.Delay(450, cancellationToken);
        }

        return IsGameStarted(game)
            ? new LoginResult(LoginOutcome.Success)
            : new LoginResult(LoginOutcome.Timeout);
    }

    private static string CollectVisibleText(AutomationElement root)
    {
        var sb = new StringBuilder();
        try
        {
            var texts = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            foreach (AutomationElement item in texts)
            {
                try
                {
                    if (!item.Current.IsOffscreen && !string.IsNullOrWhiteSpace(item.Current.Name))
                    {
                        sb.Append(' ').Append(item.Current.Name);
                    }
                }
                catch
                {
                    // Skip stale text nodes.
                }
            }
        }
        catch
        {
            // Ignore transient UIA failures.
        }

        return sb.ToString().ToLowerInvariant();
    }

    private static bool ContainsAny(string haystack, IEnumerable<string> needles) =>
        needles.Any(n => haystack.Contains(n, StringComparison.Ordinal));

    private static bool IsGameStarted(RiotGame game) => game switch
    {
        RiotGame.LeagueOfLegends => Win32InputHelper.IsAnyProcessRunning("LeagueClient", "LeagueClientUx"),
        RiotGame.Valorant => Win32InputHelper.IsAnyProcessRunning(ValorantProcessName),
        _ => false
    };

    private string GetDiagLogPath() => _paths.DiagnosticLogPath;

    private void InitDiagLog()
    {
        try
        {
            var path = GetDiagLogPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] --- RiftSwitch Login Log ---{Environment.NewLine}");
        }
        catch
        {
            // Diagnostic log is purely best-effort.
        }
    }

    private void WriteDiagLog(string message)
    {
        try
        {
            var path = GetDiagLogPath();
            File.AppendAllText(path, $"[{DateTimeOffset.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostic log is purely best-effort.
        }
    }
}
