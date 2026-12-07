using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Windows.Automation;

namespace RiftSwitch.Services;

public enum LoginOutcome
{
    Success,
    ManualVerificationRequired,
    InvalidCredentials,
    RiotPathMissing,
    ElevatedPermissionError,
    Timeout,
    Cancelled,
    Error
}

public sealed record LoginResult(LoginOutcome Outcome, string? Detail = null);

public enum SwitchStage
{
    ClosingSession,
    LaunchingRiot,
    WaitingForLoginFields,
    TypingCredentials,
    WaitingForLeague
}

/// <summary>
/// Handles clean Riot Client sign-out, launching League of Legends, and UIA-driven credential input.
/// Never attempts to solve or bypass 2FA or CAPTCHAs; pauses and hands control to the user when detected.
/// </summary>
public sealed class RiotClientAutomationService
{
    private static readonly string[] ProcessesToClose =
    [
        "LeagueClient",
        "LeagueClientUx",
        "LeagueClientUxRender",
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

    public bool IsGameMatchRunning() =>
        IsAnyProcessRunning("League of Legends");

    public async Task<LoginResult> SwitchAndLaunchLeagueAsync(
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

        try
        {
            progress?.Report(SwitchStage.ClosingSession);
            await SignOutAndCloseExistingAsync(cancellationToken);

            progress?.Report(SwitchStage.LaunchingRiot);
            StartRiotClientForLeague(riotClientServicesPath);

            progress?.Report(SwitchStage.WaitingForLoginFields);
            var hwnd = await WaitForRiotClientWindowAsync(TimeSpan.FromSeconds(30), cancellationToken);
            if (hwnd == IntPtr.Zero)
            {
                if (IsLeagueClientRunning())
                {
                    return new LoginResult(LoginOutcome.Success);
                }
                return new LoginResult(LoginOutcome.Timeout, "Riot Client window did not appear in time.");
            }

            var fields = await WaitForLoginFieldsAsync(hwnd, TimeSpan.FromSeconds(25), cancellationToken);
            if (fields.ElevationBlocked)
            {
                return new LoginResult(LoginOutcome.ElevatedPermissionError);
            }

            // If LeagueClient already started directly (for example if private settings could not be cleared), report success.
            if (fields.LeagueAlreadyStarted)
            {
                return new LoginResult(LoginOutcome.Success);
            }

            if (fields.UsernameBox is null || fields.PasswordBox is null)
            {
                return new LoginResult(LoginOutcome.Timeout, "Riot Client login fields were not detected.");
            }

            // Small settle delay for CEF/React event handlers.
            await Task.Delay(300, cancellationToken);

            progress?.Report(SwitchStage.TypingCredentials);
            await FillAndSubmitAsync(hwnd, fields.UsernameBox, fields.PasswordBox, username, password, cancellationToken);

            progress?.Report(SwitchStage.WaitingForLeague);
            return await MonitorPostSubmitAsync(hwnd, TimeSpan.FromSeconds(25), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new LoginResult(LoginOutcome.Cancelled);
        }
        catch (UnauthorizedAccessException)
        {
            return new LoginResult(LoginOutcome.ElevatedPermissionError);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            return new LoginResult(LoginOutcome.ElevatedPermissionError);
        }
        catch (Exception ex)
        {
            return new LoginResult(LoginOutcome.Error, ex.Message);
        }
    }

    private static async Task SignOutAndCloseExistingAsync(CancellationToken cancellationToken)
    {
        await TryDeleteRiotClientSessionAsync(cancellationToken);
        await TerminateRiotProcessesAsync(cancellationToken);
        await TryClearPersistentSessionFileAsync(cancellationToken);
    }

    private static async Task TryDeleteRiotClientSessionAsync(CancellationToken cancellationToken)
    {
        var lockfilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Riot Games",
            "Riot Client",
            "Config",
            "lockfile");

        if (!File.Exists(lockfilePath))
        {
            return;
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
            if (parts.Length < 5 || !int.TryParse(parts[2], out var port))
            {
                return;
            }

            var password = parts[3];
            var protocol = parts[4];

            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (req, _, _, _) =>
                    req.RequestUri is { IsLoopback: true }
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
            var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{password}"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", auth);

            using var response = await client.DeleteAsync($"{protocol}://127.0.0.1:{port}/rso-auth/v1/session", cancellationToken);
            _ = response.StatusCode;
        }
        catch
        {
            // Best-effort graceful logout; process termination and session file cleanup follow.
        }
    }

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

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsAnyProcessRunning(ProcessesToClose))
            {
                break;
            }
            await Task.Delay(150, cancellationToken);
        }

        foreach (var proc in targets)
        {
            proc.Dispose();
        }

        await Task.Delay(250, cancellationToken);
    }

    private static async Task TryClearPersistentSessionFileAsync(CancellationToken cancellationToken)
    {
        // Only remove RiotGamesPrivateSettings.yaml (persistent login tokens), preserving RiotClientSettings.yaml.
        var privateSettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Riot Games",
            "Riot Client",
            "Data",
            "RiotGamesPrivateSettings.yaml");

        if (!File.Exists(privateSettingsPath))
        {
            return;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                File.Delete(privateSettingsPath);
                return;
            }
            catch
            {
                if (attempt == 0)
                {
                    await Task.Delay(150, cancellationToken);
                }
            }
        }
    }

    private static void StartRiotClientForLeague(string riotClientServicesPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = riotClientServicesPath,
            Arguments = "--launch-product=league_of_legends --launch-patchline=live",
            UseShellExecute = true
        };
        using var _ = Process.Start(startInfo);
    }

    private static async Task<IntPtr> WaitForRiotClientWindowAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsLeagueClientRunning())
            {
                return IntPtr.Zero;
            }

            var procs = Process.GetProcessesByName("RiotClientUx");
            try
            {
                foreach (var proc in procs)
                {
                    proc.Refresh();
                    if (proc.MainWindowHandle != IntPtr.Zero)
                    {
                        return proc.MainWindowHandle;
                    }
                }
            }
            finally
            {
                foreach (var proc in procs)
                {
                    proc.Dispose();
                }
            }

            await Task.Delay(250, cancellationToken);
        }

        return IntPtr.Zero;
    }

    private sealed record LoginFieldsResult(
        AutomationElement? UsernameBox,
        AutomationElement? PasswordBox,
        bool ElevationBlocked,
        bool LeagueAlreadyStarted);

    private static async Task<LoginFieldsResult> WaitForLoginFieldsAsync(
        IntPtr hwnd,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsLeagueClientRunning())
            {
                return new LoginFieldsResult(null, null, false, true);
            }

            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root is not null)
                {
                    var (userBox, passBox) = FindCredentialInputs(root);
                    if (userBox is not null && passBox is not null)
                    {
                        return new LoginFieldsResult(userBox, passBox, false, false);
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                return new LoginFieldsResult(null, null, true, false);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                return new LoginFieldsResult(null, null, true, false);
            }
            catch
            {
                // UIA tree may still be initializing inside CEF.
            }

            await Task.Delay(350, cancellationToken);
        }

        return new LoginFieldsResult(null, null, false, false);
    }

    private static (AutomationElement? UsernameBox, AutomationElement? PasswordBox) FindCredentialInputs(AutomationElement root)
    {
        var edits = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
        var nonPasswordEdits = new List<AutomationElement>();
        AutomationElement? passwordBox = null;

        foreach (AutomationElement edit in edits)
        {
            try
            {
                var current = edit.Current;
                if (!current.IsEnabled || current.IsOffscreen)
                {
                    continue;
                }

                if (current.IsPassword)
                {
                    passwordBox ??= edit;
                }
                else
                {
                    nonPasswordEdits.Add(edit);
                }
            }
            catch
            {
                // Ignore stale elements during CEF re-render.
            }
        }

        AutomationElement? usernameBox = nonPasswordEdits.FirstOrDefault(e =>
        {
            var label = $"{e.Current.Name} {e.Current.AutomationId}".ToLowerInvariant();
            return label.Contains("username") || label.Contains("user") || label.Contains("identifiant") || label.Contains("nom");
        }) ?? nonPasswordEdits.FirstOrDefault();

        return (usernameBox, passwordBox);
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
            var root = AutomationElement.FromHandle(hwnd);
            if (root is not null)
            {
                var (freshUser, freshPass) = FindCredentialInputs(root);
                if (freshUser is not null)
                {
                    usernameBox = freshUser;
                    passwordBox = freshPass ?? passwordBox;
                    await FocusElementWithRetryAsync(hwnd, usernameBox, cancellationToken);
                }
            }
        }

        Win32InputHelper.SendKeyComboCtrlA();
        await Task.Delay(40, cancellationToken);
        Win32InputHelper.SendVirtualKey(Win32InputHelper.VkBack);
        await Task.Delay(40, cancellationToken);
        Win32InputHelper.SendUnicodeText(username);
        await Task.Delay(120, cancellationToken);

        // Re-resolve password input in case React re-rendered the DOM after typing username.
        var refreshedRoot = AutomationElement.FromHandle(hwnd);
        if (refreshedRoot is not null)
        {
            var (_, freshPassBox) = FindCredentialInputs(refreshedRoot);
            if (freshPassBox is not null)
            {
                passwordBox = freshPassBox;
            }
        }

        await FocusElementWithRetryAsync(hwnd, passwordBox, cancellationToken);
        Win32InputHelper.SendKeyComboCtrlA();
        await Task.Delay(40, cancellationToken);
        Win32InputHelper.SendVirtualKey(Win32InputHelper.VkBack);
        await Task.Delay(40, cancellationToken);
        Win32InputHelper.SendUnicodeText(password);
        await Task.Delay(180, cancellationToken);

        if (!TryClickSubmitButton(hwnd))
        {
            Win32InputHelper.SendVirtualKey(Win32InputHelper.VkReturn);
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
                // Retry on transient UIA focus timing errors.
            }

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
                    var isSignIn = label.Contains("sign in") ||
                                   label.Contains("submit") ||
                                   label.Contains("connexion") ||
                                   label.Contains("connecter");

                    if (isSignIn && button.TryGetCurrentPattern(InvokePattern.Pattern, out var patternObj))
                    {
                        ((InvokePattern)patternObj).Invoke();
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
        IntPtr hwnd,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        DateTime? missingPasswordSince = null;
        DateTime? riotUxClosedSince = null;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsLeagueClientRunning())
            {
                return new LoginResult(LoginOutcome.Success);
            }

            if (!IsAnyProcessRunning("RiotClientUx"))
            {
                riotUxClosedSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - riotUxClosedSince.Value >= TimeSpan.FromSeconds(3))
                {
                    return IsLeagueClientRunning()
                        ? new LoginResult(LoginOutcome.Success)
                        : new LoginResult(LoginOutcome.Timeout, "Riot Client closed before League of Legends launched.");
                }
            }
            else
            {
                riotUxClosedSince = null;
            }

            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root is not null)
                {
                    var (_, passBox) = FindCredentialInputs(root);
                    var visibleText = CollectVisibleText(root);

                    if (ContainsAny(visibleText, InvalidCredentialHints))
                    {
                        return new LoginResult(LoginOutcome.InvalidCredentials);
                    }

                    if (ContainsAny(visibleText, ManualChallengeHints))
                    {
                        // Give a short grace period in case Riot Client is merely transitioning to League launch.
                        await Task.Delay(900, cancellationToken);
                        if (IsLeagueClientRunning())
                        {
                            return new LoginResult(LoginOutcome.Success);
                        }

                        Win32InputHelper.BringWindowToFront(hwnd);
                        return new LoginResult(LoginOutcome.ManualVerificationRequired);
                    }

                    if (passBox is null)
                    {
                        // Password field may disappear transiently during the post-submit loading spinner.
                        missingPasswordSince ??= DateTime.UtcNow;
                        if (DateTime.UtcNow - missingPasswordSince.Value >= TimeSpan.FromSeconds(4.5))
                        {
                            if (IsLeagueClientRunning())
                            {
                                return new LoginResult(LoginOutcome.Success);
                            }

                            var refreshedText = CollectVisibleText(root);
                            if (ContainsAny(refreshedText, InvalidCredentialHints))
                            {
                                return new LoginResult(LoginOutcome.InvalidCredentials);
                            }

                            Win32InputHelper.BringWindowToFront(hwnd);
                            return new LoginResult(LoginOutcome.ManualVerificationRequired);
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
                // Window might be closing while handing off to LeagueClient.
            }

            await Task.Delay(450, cancellationToken);
        }

        return IsLeagueClientRunning()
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

    private static bool IsLeagueClientRunning() =>
        IsAnyProcessRunning("LeagueClient", "LeagueClientUx");

    private static bool IsAnyProcessRunning(params string[] names)
    {
        foreach (var name in names)
        {
            var procs = Process.GetProcessesByName(name);
            var any = procs.Length > 0;
            foreach (var p in procs)
            {
                p.Dispose();
            }

            if (any)
            {
                return true;
            }
        }

        return false;
    }
}
