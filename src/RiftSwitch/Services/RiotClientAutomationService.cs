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

internal enum RiotSessionState
{
    Unknown,
    SignedOut,
    SignedInKnown,
    SignedInUnknown
}

internal sealed record RiotSessionProbe(RiotSessionState State, string? Username = null, string? RiotId = null);

public sealed record ActiveRiotSessionSnapshot(
    bool IsRiotClientRunning,
    bool IsValorantRunning,
    bool IsSignedIn,
    string? Username,
    string? RiotId,
    string SessionStateLabel);

internal sealed record RiotLockfileInfo(int Pid, int Port, string Password, string Protocol);

internal sealed record RiotSignOutResponse(bool IsSuccess, int? StatusCode);

// A PID alone can be reused while a confirmation dialog or the Riot Client is open.
internal readonly record struct GameProcessIdentity(int Id, DateTime? StartedUtc)
{
    public bool IsApprovedBy(IReadOnlyList<GameProcessIdentity> approved) =>
        StartedUtc.HasValue && approved.Contains(this);
}

internal sealed record CredentialFieldProbe(
    IntPtr ResolvedWindow,
    AutomationElement? UsernameBox,
    AutomationElement? PasswordBox,
    bool HasFields,
    bool ElevationBlocked,
    bool ManualChallenge);

internal sealed record RiotAutomationTimings(
    TimeSpan InitialStateTimeout,
    TimeSpan SignOutSettleTimeout,
    TimeSpan SignOutRetryWaitTimeout,
    TimeSpan SignOutDiskFlushGrace,
    TimeSpan ReuseSessionGameLaunchTimeout,
    TimeSpan ReuseSessionBootstrapExtension,
    TimeSpan LoginWindowTimeout,
    TimeSpan LoginFieldsTimeout,
    TimeSpan PostSignOutRestartThreshold,
    TimeSpan PostSubmitTimeout,
    TimeSpan PollInterval,
    TimeSpan PreTypingSettleDelay,
    TimeSpan ManualChallengeConfirmDelay)
{
    public static RiotAutomationTimings Default { get; } = new(
        InitialStateTimeout: TimeSpan.FromSeconds(30),
        SignOutSettleTimeout: TimeSpan.FromSeconds(10),
        SignOutRetryWaitTimeout: TimeSpan.FromSeconds(4),
        SignOutDiskFlushGrace: TimeSpan.FromMilliseconds(600),
        ReuseSessionGameLaunchTimeout: TimeSpan.FromSeconds(20),
        ReuseSessionBootstrapExtension: TimeSpan.FromSeconds(10),
        LoginWindowTimeout: TimeSpan.FromSeconds(30),
        LoginFieldsTimeout: TimeSpan.FromSeconds(25),
        PostSignOutRestartThreshold: TimeSpan.FromSeconds(10),
        PostSubmitTimeout: TimeSpan.FromSeconds(25),
        PollInterval: TimeSpan.FromMilliseconds(300),
        PreTypingSettleDelay: TimeSpan.FromMilliseconds(300),
        ManualChallengeConfirmDelay: TimeSpan.FromMilliseconds(900));
}

internal interface IRiotAutomationBackend
{
    IReadOnlyList<GameProcessIdentity> GetRunningMatches();
    bool IsGameStarted(RiotGame game);
    bool IsGameBootstrapping(RiotGame game);
    bool IsAnyRiotClientProcessRunning();
    Task<RiotSessionProbe> ProbeSessionAsync(CancellationToken cancellationToken);
    Task<RiotSignOutResponse> SendSignOutAsync(CancellationToken cancellationToken);
    Task TerminateGameProcessesAsync(IReadOnlyList<GameProcessIdentity> approvedMatches, CancellationToken cancellationToken);
    Task TerminateRiotClientAsync(CancellationToken cancellationToken);
    void StartRiotClient(ProcessStartInfo startInfo);
    IntPtr FindRiotClientWindow();
    void BringWindowToFront(IntPtr hwnd);
    void WakeAccessibility(IntPtr hwnd);
    CredentialFieldProbe ProbeLoginFields(IntPtr hwnd, bool checkManualChallenge);
    Task FillAndSubmitAsync(
        IntPtr hwnd,
        AutomationElement? usernameBox,
        AutomationElement? passwordBox,
        string username,
        string password,
        CancellationToken cancellationToken);
    Task<LoginResult> MonitorPostSubmitAsync(RiotGame game, IntPtr hwnd, TimeSpan timeout, CancellationToken cancellationToken);
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
    DateTime UtcNow { get; }
}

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

    internal sealed class FocusLostDuringInputException : Exception;

    private readonly AppPaths _paths;
    private readonly IRiotAutomationBackend _backend;
    private readonly RiotAutomationTimings _timings;

    public RiotClientAutomationService(AppPaths? paths = null)
    {
        _paths = paths ?? new AppPaths();
        _backend = new WindowsRiotAutomationBackend(WriteDiagLog);
        _timings = RiotAutomationTimings.Default;
    }

    internal RiotClientAutomationService(
        AppPaths paths,
        IRiotAutomationBackend backend,
        RiotAutomationTimings? timings = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _timings = timings ?? RiotAutomationTimings.Default;
    }

    internal static readonly string[] RiotClientUiProcesses =
    [
        "Riot Client",
        "RiotClientUx"
    ];

    internal static readonly string[] RiotClientServiceProcesses =
    [
        "RiotClientServices",
        "Riot Client",
        "RiotClientUx",
        "RiotClientUxRender"
    ];

    internal static readonly string[] MatchProcesses =
    [
        LeagueMatchProcessName,
        ValorantProcessName,
        ValorantBootstrapProcessName
    ];

    private static readonly string[] LeagueClientProcesses =
    [
        "LeagueClient",
        "LeagueClientUx",
        "LeagueClientUxRender"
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
        "remember this app",
        "code de vérification",
        "authentification à deux facteurs",
        "se souvenir de cette appli",
        "saisissez le code",
        "vérification en deux étapes",
        "code envoyé",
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

    internal IReadOnlyList<GameProcessIdentity> GetRunningMatches() => _backend.GetRunningMatches();

    public bool IsGameMatchRunning() => GetRunningMatches().Count > 0;

    public bool IsValorantRunning() => _backend.IsGameBootstrapping(RiotGame.Valorant) || _backend.IsGameStarted(RiotGame.Valorant);

    public async Task<ActiveRiotSessionSnapshot> ProbeActiveSessionAsync(CancellationToken cancellationToken = default)
    {
        var riotRunning = _backend.IsAnyRiotClientProcessRunning();
        var valorantRunning = IsValorantRunning();
        if (!riotRunning && !valorantRunning)
        {
            return new ActiveRiotSessionSnapshot(false, false, false, null, null, "NotRunning");
        }

        var probe = await _backend.ProbeSessionAsync(cancellationToken);
        var isSignedIn = probe.State is RiotSessionState.SignedInKnown or RiotSessionState.SignedInUnknown;
        return new ActiveRiotSessionSnapshot(
            riotRunning,
            valorantRunning,
            isSignedIn,
            probe.Username,
            probe.RiotId,
            probe.State.ToString());
    }

    public Task<LoginResult> SwitchAndLaunchGameAsync(
        RiotGame game,
        string riotClientServicesPath,
        string username,
        string password,
        IProgress<SwitchStage>? progress = null,
        CancellationToken cancellationToken = default) =>
        SwitchAndLaunchGameAsync(game, riotClientServicesPath, username, password, [], progress, cancellationToken);

    internal async Task<LoginResult> SwitchAndLaunchGameAsync(
        RiotGame game,
        string riotClientServicesPath,
        string username,
        string password,
        IReadOnlyList<GameProcessIdentity> approvedMatches,
        IProgress<SwitchStage>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(riotClientServicesPath) || !File.Exists(riotClientServicesPath))
        {
            return new LoginResult(LoginOutcome.RiotPathMissing);
        }

        InitDiagLog();
        var targetUsername = username.Trim();
        WriteDiagLog($"Starting {game} switch flow via '{riotClientServicesPath}'.");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var startInfo = CreateRiotClientStartInfo(game, riotClientServicesPath);
            var session = await _backend.ProbeSessionAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            WriteDiagLog($"Initial Riot session probe: {session.State}.");

            switch (session.State)
            {
                case RiotSessionState.SignedInKnown when IsSignedInAs(session.Username, targetUsername):
                    WriteDiagLog("Active Riot Client session already matches selected account; reusing session.");
                    return await LaunchWithReusedSessionAsync(game, startInfo, targetUsername, password, progress, cancellationToken);

                case RiotSessionState.SignedInKnown:
                case RiotSessionState.SignedInUnknown:
                    WriteDiagLog($"Active Riot session ({session.State}) does not match selected account; signing out cleanly.");
                    var signOutError = await SignOutCleanlyAsync(approvedMatches, progress, cancellationToken);
                    if (signOutError is not null)
                    {
                        return signOutError;
                    }

                    return await LaunchAndLoginAsync(game, startInfo, targetUsername, password, cameFromSignOut: true, progress, cancellationToken);

                default:
                {
                    if (!_backend.IsAnyRiotClientProcessRunning() || session.State == RiotSessionState.Unknown)
                    {
                        progress?.Report(SwitchStage.LaunchingRiot);
                        WriteDiagLog("Launching Riot Client without product flags so it can restore any saved session.");
                        cancellationToken.ThrowIfCancellationRequested();
                        _backend.StartRiotClient(new ProcessStartInfo(riotClientServicesPath) { UseShellExecute = true });
                    }

                    var initial = await WaitForInitialRiotStateAsync(progress, targetUsername, cancellationToken);
                    switch (initial.Disposition)
                    {
                        case InitialWaitDisposition.Completed:
                            return initial.TerminalResult!;

                        case InitialWaitDisposition.ReuseSession:
                            return await LaunchWithReusedSessionAsync(game, startInfo, targetUsername, password, progress, cancellationToken);

                        case InitialWaitDisposition.NeedsSignOut:
                            var postWaitSignOutError = await SignOutCleanlyAsync(approvedMatches, progress, cancellationToken);
                            if (postWaitSignOutError is not null)
                            {
                                return postWaitSignOutError;
                            }

                            return await LaunchAndLoginAsync(game, startInfo, targetUsername, password, cameFromSignOut: true, progress, cancellationToken);

                        case InitialWaitDisposition.ReadyForLogin:
                            return await LaunchAndLoginAsync(game, startInfo, targetUsername, password, cameFromSignOut: false, progress, cancellationToken);

                        default:
                            throw new ArgumentOutOfRangeException(nameof(initial));
                    }
                }
            }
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

    private enum InitialWaitDisposition
    {
        ReadyForLogin,
        ReuseSession,
        NeedsSignOut,
        Completed
    }

    private sealed record InitialWaitResult(
        InitialWaitDisposition Disposition,
        LoginResult? TerminalResult = null,
        IntPtr WindowHandle = default,
        CredentialFieldProbe? LoginFields = null);

    private async Task<InitialWaitResult> WaitForInitialRiotStateAsync(
        IProgress<SwitchStage>? progress,
        string targetUsername,
        CancellationToken cancellationToken)
    {
        progress?.Report(SwitchStage.WaitingForLoginFields);
        var deadline = _backend.UtcNow + _timings.InitialStateTimeout;
        var attempt = 0;
        var hwnd = IntPtr.Zero;

        while (_backend.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var session = await _backend.ProbeSessionAsync(cancellationToken);
            if (session.State == RiotSessionState.SignedInKnown)
            {
                if (IsSignedInAs(session.Username, targetUsername))
                {
                    WriteDiagLog("Riot Client restored matching session during initial wait.");
                    return new InitialWaitResult(InitialWaitDisposition.ReuseSession);
                }

                WriteDiagLog("Riot Client restored a different account during initial wait.");
                return new InitialWaitResult(InitialWaitDisposition.NeedsSignOut);
            }

            if (session.State == RiotSessionState.SignedInUnknown)
            {
                WriteDiagLog("Riot Client restored an active session with unknown username during initial wait.");
                return new InitialWaitResult(InitialWaitDisposition.NeedsSignOut);
            }

            var liveHwnd = _backend.FindRiotClientWindow();
            if (liveHwnd != IntPtr.Zero)
            {
                if (hwnd == IntPtr.Zero)
                {
                    _backend.BringWindowToFront(liveHwnd);
                }

                hwnd = liveHwnd;
            }

            if (hwnd != IntPtr.Zero)
            {
                if (attempt == 0 || attempt % 4 == 0)
                {
                    _backend.WakeAccessibility(hwnd);
                }

                var checkManual = attempt == 0 || attempt % 3 == 0;
                attempt++;

                var fields = _backend.ProbeLoginFields(hwnd, checkManual);
                if (fields.ElevationBlocked)
                {
                    WriteDiagLog("Blocked by UIA elevation mismatch during initial wait (Run as Administrator).");
                    return new InitialWaitResult(InitialWaitDisposition.Completed, new LoginResult(LoginOutcome.ElevatedPermissionError));
                }

                if (fields.ManualChallenge)
                {
                    var resolvedHwnd = fields.ResolvedWindow != IntPtr.Zero ? fields.ResolvedWindow : hwnd;
                    _backend.BringWindowToFront(resolvedHwnd);
                    WriteDiagLog("Manual verification (2FA/CAPTCHA) detected during initial wait.");
                    return new InitialWaitResult(InitialWaitDisposition.Completed, new LoginResult(LoginOutcome.ManualVerificationRequired));
                }

                if (fields.HasFields)
                {
                    var resolvedHwnd = fields.ResolvedWindow != IntPtr.Zero ? fields.ResolvedWindow : hwnd;
                    WriteDiagLog("Detected signed-out Riot Client login fields.");
                    return new InitialWaitResult(InitialWaitDisposition.ReadyForLogin, WindowHandle: resolvedHwnd, LoginFields: fields);
                }
            }

            await _backend.DelayAsync(_timings.PollInterval, cancellationToken);
        }

        var finalHwnd = hwnd != IntPtr.Zero ? hwnd : _backend.FindRiotClientWindow();
        if (finalHwnd != IntPtr.Zero)
        {
            _backend.BringWindowToFront(finalHwnd);
            WriteDiagLog("Timeout waiting for Riot Client session or login fields while window is open.");
            return new InitialWaitResult(InitialWaitDisposition.Completed, new LoginResult(LoginOutcome.RiotSignOutRequired));
        }

        WriteDiagLog("Timeout waiting for Riot Client window during initial wait.");
        return new InitialWaitResult(
            InitialWaitDisposition.Completed,
            new LoginResult(LoginOutcome.Timeout, "Riot Client window did not appear in time."));
    }

    private async Task<LoginResult?> SignOutCleanlyAsync(
        IReadOnlyList<GameProcessIdentity> approvedMatches,
        IProgress<SwitchStage>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(SwitchStage.ClosingSession);
        cancellationToken.ThrowIfCancellationRequested();
        var matches = GetRunningMatches();
        if (matches.Any(match => !match.IsApprovedBy(approvedMatches)))
        {
            WriteDiagLog("Stopped before closing a game that was not confirmed.");
            return new LoginResult(LoginOutcome.GameStillRunning);
        }

        WriteDiagLog("Closing the League client and confirmed games before sign-out.");
        await _backend.TerminateGameProcessesAsync(matches, cancellationToken);
        if (IsGameMatchRunning())
        {
            WriteDiagLog("Game process still running after close attempt.");
            return new LoginResult(LoginOutcome.GameStillRunning);
        }

        var signOut = await _backend.SendSignOutAsync(cancellationToken);
        if (!signOut.IsSuccess && signOut.StatusCode != 404)
        {
            WriteDiagLog($"Sign-out request failed (status={signOut.StatusCode?.ToString() ?? "null"}); retrying once.");
            await _backend.DelayAsync(TimeSpan.FromMilliseconds(400), cancellationToken);
            if (IsGameMatchRunning()) return new LoginResult(LoginOutcome.GameStillRunning);
            signOut = await _backend.SendSignOutAsync(cancellationToken);
        }

        if (!signOut.IsSuccess)
        {
            var probe = await _backend.ProbeSessionAsync(cancellationToken);
            if (probe.State is RiotSessionState.SignedOut or RiotSessionState.Unknown)
            {
                WriteDiagLog($"Sign-out returned {signOut.StatusCode?.ToString() ?? "null"}, but session is already {probe.State}.");
                await _backend.DelayAsync(_timings.SignOutDiskFlushGrace, cancellationToken);
                return null;
            }

            WriteDiagLog($"Sign-out failed (status={signOut.StatusCode?.ToString() ?? "null"}) and session stays {probe.State}.");
            BringVisibleRiotWindowToFront();
            return new LoginResult(LoginOutcome.RiotSignOutRequired);
        }

        if (await WaitForSignedOutAsync(_timings.SignOutSettleTimeout, cancellationToken))
        {
            await _backend.DelayAsync(_timings.SignOutDiskFlushGrace, cancellationToken);
            WriteDiagLog("Riot Client session cleared cleanly.");
            return null;
        }

        WriteDiagLog("Session did not settle as signed out within timeout; retrying sign-out once.");
        if (IsGameMatchRunning()) return new LoginResult(LoginOutcome.GameStillRunning);
        _ = await _backend.SendSignOutAsync(cancellationToken);
        if (await WaitForSignedOutAsync(_timings.SignOutRetryWaitTimeout, cancellationToken))
        {
            await _backend.DelayAsync(_timings.SignOutDiskFlushGrace, cancellationToken);
            WriteDiagLog("Riot Client session cleared cleanly on retry.");
            return null;
        }

        WriteDiagLog("Riot Client session remained active after sign-out retries.");
        BringVisibleRiotWindowToFront();
        return new LoginResult(LoginOutcome.RiotSignOutRequired);
    }

    private async Task<bool> WaitForSignedOutAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = _backend.UtcNow + timeout;
        while (_backend.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var probe = await _backend.ProbeSessionAsync(cancellationToken);
            if (probe.State is RiotSessionState.SignedOut or RiotSessionState.Unknown)
            {
                return true;
            }

            await _backend.DelayAsync(_timings.PollInterval, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var finalProbe = await _backend.ProbeSessionAsync(cancellationToken);
        return finalProbe.State is RiotSessionState.SignedOut or RiotSessionState.Unknown;
    }

    private async Task<LoginResult> LaunchWithReusedSessionAsync(
        RiotGame game,
        ProcessStartInfo startInfo,
        string targetUsername,
        string password,
        IProgress<SwitchStage>? progress,
        CancellationToken cancellationToken)
    {
        if (_backend.IsGameStarted(game))
        {
            WriteDiagLog("Selected game is already running for the active Riot session.");
            return new LoginResult(LoginOutcome.Success);
        }

        progress?.Report(SwitchStage.LaunchingRiot);
        cancellationToken.ThrowIfCancellationRequested();
        _backend.StartRiotClient(startInfo);
        progress?.Report(SwitchStage.WaitingForGame);

        return await WaitForReusedSessionAfterStartAsync(game, targetUsername, password, progress, cancellationToken);
    }

    private async Task<LoginResult> WaitForReusedSessionAfterStartAsync(
        RiotGame game,
        string targetUsername,
        string password,
        IProgress<SwitchStage>? progress,
        CancellationToken cancellationToken)
    {
        var deadline = _backend.UtcNow + _timings.ReuseSessionGameLaunchTimeout;
        var bootstrapExtended = false;
        var seenWindow = false;
        var iteration = 0;
        var hwnd = IntPtr.Zero;

        while (_backend.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_backend.IsGameStarted(game))
            {
                return await VerifyGameLaunchSessionAsync(targetUsername, cancellationToken);
            }

            if (!bootstrapExtended && _backend.IsGameBootstrapping(game))
            {
                bootstrapExtended = true;
                deadline += _timings.ReuseSessionBootstrapExtension;
                WriteDiagLog($"Detected {game} bootstrapping; extending session-reuse wait.");
            }

            var liveHwnd = _backend.FindRiotClientWindow();
            if (liveHwnd != IntPtr.Zero)
            {
                hwnd = liveHwnd;
            }

            var shouldProbe = iteration % 4 == 0 || (hwnd != IntPtr.Zero && !seenWindow);
            iteration++;

            if (shouldProbe)
            {
                var sessionProbe = await _backend.ProbeSessionAsync(cancellationToken);
                if (sessionProbe.State == RiotSessionState.SignedInKnown &&
                    !IsSignedInAs(sessionProbe.Username, targetUsername))
                {
                    WriteDiagLog("Active Riot session switched to a different account during launch.");
                    BringVisibleRiotWindowToFront();
                    return new LoginResult(LoginOutcome.RiotSignOutRequired);
                }

                if (hwnd != IntPtr.Zero)
                {
                    seenWindow = true;
                    _backend.WakeAccessibility(hwnd);

                    if (sessionProbe.State == RiotSessionState.SignedOut)
                    {
                        var loginFields = _backend.ProbeLoginFields(hwnd, checkManualChallenge: false);
                        if (loginFields.ElevationBlocked)
                        {
                            WriteDiagLog("Blocked by UIA elevation mismatch while checking expired session.");
                            return new LoginResult(LoginOutcome.ElevatedPermissionError);
                        }

                        if (loginFields.HasFields)
                        {
                            var resolvedHwnd = loginFields.ResolvedWindow != IntPtr.Zero ? loginFields.ResolvedWindow : hwnd;
                            WriteDiagLog("Cached Riot session expired during launch; falling back to credential login.");
                            return await CompleteCredentialLoginAsync(
                                game, resolvedHwnd, loginFields, targetUsername, password, progress, cancellationToken);
                        }
                    }

                    var challengeProbe = _backend.ProbeLoginFields(hwnd, checkManualChallenge: true);
                    if (challengeProbe.ElevationBlocked)
                    {
                        WriteDiagLog("Blocked by UIA elevation mismatch while waiting for game launch.");
                        return new LoginResult(LoginOutcome.ElevatedPermissionError);
                    }

                    if (challengeProbe.ManualChallenge)
                    {
                        await _backend.DelayAsync(_timings.ManualChallengeConfirmDelay, cancellationToken);
                        if (_backend.IsGameStarted(game))
                        {
                            return await VerifyGameLaunchSessionAsync(targetUsername, cancellationToken);
                        }

                        var resolvedHwnd = challengeProbe.ResolvedWindow != IntPtr.Zero ? challengeProbe.ResolvedWindow : hwnd;
                        _backend.BringWindowToFront(resolvedHwnd);
                        WriteDiagLog("Manual verification (2FA/CAPTCHA) detected while reusing session.");
                        return new LoginResult(LoginOutcome.ManualVerificationRequired);
                    }
                }
            }

            await _backend.DelayAsync(_timings.PollInterval, cancellationToken);
        }

        if (_backend.IsGameStarted(game))
        {
            return await VerifyGameLaunchSessionAsync(targetUsername, cancellationToken);
        }

        var finalHwnd = hwnd != IntPtr.Zero ? hwnd : _backend.FindRiotClientWindow();
        if (finalHwnd != IntPtr.Zero)
        {
            WriteDiagLog("Game did not auto-start while reusing session; bringing Riot Client to front.");
            _backend.BringWindowToFront(finalHwnd);
            return new LoginResult(LoginOutcome.RiotClientActionRequired);
        }

        WriteDiagLog("Timeout waiting for game to launch with reused session.");
        return new LoginResult(LoginOutcome.Timeout, "Riot Client window did not appear in time.");
    }

    private async Task<LoginResult> VerifyGameLaunchSessionAsync(
        string targetUsername,
        CancellationToken cancellationToken)
    {
        var verify = await _backend.ProbeSessionAsync(cancellationToken);
        if (verify.State == RiotSessionState.SignedInKnown && !IsSignedInAs(verify.Username, targetUsername))
        {
            WriteDiagLog("Game started, but active Riot Client session belongs to a different account.");
            BringVisibleRiotWindowToFront();
            return new LoginResult(LoginOutcome.RiotSignOutRequired);
        }

        WriteDiagLog("Selected game started using the existing Riot Client session.");
        return new LoginResult(LoginOutcome.Success);
    }

    private async Task<LoginResult> LaunchAndLoginAsync(
        RiotGame game,
        ProcessStartInfo startInfo,
        string targetUsername,
        string password,
        bool cameFromSignOut,
        IProgress<SwitchStage>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(SwitchStage.LaunchingRiot);
        cancellationToken.ThrowIfCancellationRequested();
        if (cameFromSignOut && IsGameMatchRunning()) return new LoginResult(LoginOutcome.GameStillRunning);
        _backend.StartRiotClient(startInfo);
        progress?.Report(SwitchStage.WaitingForLoginFields);

        var deadline = _backend.UtcNow + _timings.LoginWindowTimeout;
        var waitStartedUtc = _backend.UtcNow;
        var restartedAfterSignOut = false;
        var attempt = 0;
        var hwnd = IntPtr.Zero;

        while (_backend.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_backend.IsGameStarted(game))
            {
                var verify = await _backend.ProbeSessionAsync(cancellationToken);
                if (verify.State == RiotSessionState.SignedInKnown && IsSignedInAs(verify.Username, targetUsername))
                {
                    WriteDiagLog($"{game} started for selected account during login wait.");
                    return new LoginResult(LoginOutcome.Success);
                }

                WriteDiagLog($"{game} started during login wait, but session did not match selected account.");
                BringVisibleRiotWindowToFront();
                return new LoginResult(LoginOutcome.RiotSignOutRequired);
            }

            var session = await _backend.ProbeSessionAsync(cancellationToken);
            if (session.State == RiotSessionState.SignedInKnown)
            {
                if (IsSignedInAs(session.Username, targetUsername))
                {
                    WriteDiagLog("Selected account became active during login wait; waiting for game launch.");
                    progress?.Report(SwitchStage.WaitingForGame);
                    return await WaitForReusedSessionAfterStartAsync(game, targetUsername, password, progress, cancellationToken);
                }

                WriteDiagLog("Riot Client restored a different account after sign-out.");
                BringVisibleRiotWindowToFront();
                return new LoginResult(LoginOutcome.RiotSignOutRequired);
            }

            if (session.State == RiotSessionState.SignedInUnknown)
            {
                WriteDiagLog("Riot Client has an active session with unknown username during login wait.");
                BringVisibleRiotWindowToFront();
                return new LoginResult(LoginOutcome.RiotSignOutRequired);
            }

            var liveHwnd = _backend.FindRiotClientWindow();
            if (liveHwnd != IntPtr.Zero)
            {
                if (hwnd == IntPtr.Zero)
                {
                    _backend.BringWindowToFront(liveHwnd);
                    deadline = _backend.UtcNow + _timings.LoginFieldsTimeout;
                    WriteDiagLog($"Detected Riot Client window HWND=0x{liveHwnd.ToInt64():X}.");
                }

                hwnd = liveHwnd;
            }

            var restartDue = cameFromSignOut &&
                !restartedAfterSignOut &&
                _backend.UtcNow - waitStartedUtc >= _timings.PostSignOutRestartThreshold &&
                session.State is RiotSessionState.SignedOut or RiotSessionState.Unknown;

            if (hwnd != IntPtr.Zero)
            {
                if (attempt == 0 || attempt % 4 == 0)
                {
                    _backend.WakeAccessibility(hwnd);
                }

                var checkManual = restartDue || attempt % 3 == 0;
                attempt++;

                var fields = _backend.ProbeLoginFields(hwnd, checkManual);
                if (fields.ElevationBlocked)
                {
                    WriteDiagLog("Blocked by UIA elevation mismatch (Run as Administrator).");
                    return new LoginResult(LoginOutcome.ElevatedPermissionError);
                }

                if (fields.HasFields)
                {
                    var resolvedHwnd = fields.ResolvedWindow != IntPtr.Zero ? fields.ResolvedWindow : hwnd;
                    return await CompleteCredentialLoginAsync(
                        game, resolvedHwnd, fields, targetUsername, password, progress, cancellationToken);
                }

                if (fields.ManualChallenge)
                {
                    var resolvedHwnd = fields.ResolvedWindow != IntPtr.Zero ? fields.ResolvedWindow : hwnd;
                    _backend.BringWindowToFront(resolvedHwnd);
                    WriteDiagLog("Manual verification (2FA/CAPTCHA) detected while waiting for login fields.");
                    return new LoginResult(LoginOutcome.ManualVerificationRequired);
                }
            }

            if (restartDue)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsGameMatchRunning()) return new LoginResult(LoginOutcome.GameStillRunning);
                WriteDiagLog("Login screen did not appear after clean sign-out; restarting Riot Client once.");
                restartedAfterSignOut = true;
                await _backend.TerminateRiotClientAsync(cancellationToken);
                progress?.Report(SwitchStage.LaunchingRiot);
                cancellationToken.ThrowIfCancellationRequested();
                if (IsGameMatchRunning()) return new LoginResult(LoginOutcome.GameStillRunning);
                _backend.StartRiotClient(startInfo);
                progress?.Report(SwitchStage.WaitingForLoginFields);
                hwnd = IntPtr.Zero;
                attempt = 0;
                deadline = _backend.UtcNow + _timings.LoginWindowTimeout;
            }

            await _backend.DelayAsync(_timings.PollInterval, cancellationToken);
        }

        if (hwnd == IntPtr.Zero)
        {
            WriteDiagLog("Timeout waiting for visible Riot Client window.");
            return new LoginResult(LoginOutcome.Timeout, "Riot Client window did not appear in time.");
        }

        WriteDiagLog("Timeout waiting for UIA credential input fields.");
        return new LoginResult(LoginOutcome.Timeout, "Riot Client login fields were not detected.");
    }

    private async Task<LoginResult> CompleteCredentialLoginAsync(
        RiotGame game,
        IntPtr hwnd,
        CredentialFieldProbe fields,
        string targetUsername,
        string password,
        IProgress<SwitchStage>? progress,
        CancellationToken cancellationToken)
    {
        // Small settle delay for Electron/React event handlers.
        await _backend.DelayAsync(_timings.PreTypingSettleDelay, cancellationToken);

        progress?.Report(SwitchStage.TypingCredentials);
        await _backend.FillAndSubmitAsync(hwnd, fields.UsernameBox, fields.PasswordBox, targetUsername, password, cancellationToken);

        progress?.Report(SwitchStage.WaitingForGame);
        var outcome = await _backend.MonitorPostSubmitAsync(game, hwnd, _timings.PostSubmitTimeout, cancellationToken);
        WriteDiagLog($"Post-submit outcome: {outcome.Outcome} ({outcome.Detail ?? "ok"}).");
        return outcome;
    }

    private void BringVisibleRiotWindowToFront()
    {
        var hwnd = _backend.FindRiotClientWindow();
        if (hwnd != IntPtr.Zero)
        {
            _backend.BringWindowToFront(hwnd);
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

    private sealed record RiotHttpResponse(bool IsSuccessStatusCode, int StatusCode, string Body);

    internal static bool TryParseLockfile(
        string content,
        Func<int, bool> isProcessAlive,
        out RiotLockfileInfo? info)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var parts = content.Trim().Split(':');
        if (parts.Length != 5 ||
            !int.TryParse(parts[1], out var pid) || pid <= 0 ||
            !int.TryParse(parts[2], out var port) || port is <= 0 or > 65535 ||
            string.IsNullOrWhiteSpace(parts[3]) ||
            !string.Equals(parts[4], "https", StringComparison.OrdinalIgnoreCase) ||
            !isProcessAlive(pid))
        {
            return false;
        }

        info = new RiotLockfileInfo(pid, port, parts[3], parts[4]);
        return true;
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            // Process exists but access to HasExited may be restricted (e.g. elevated process).
            return true;
        }
    }

    private static async Task<RiotLockfileInfo?> TryReadActiveLockfileAsync(CancellationToken cancellationToken)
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

            return TryParseLockfile(content, IsProcessAlive, out var info) ? info : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<RiotHttpResponse?> TrySendRiotClientRequestAsync(
        HttpMethod method,
        string endpoint,
        CancellationToken cancellationToken,
        RiotLockfileInfo? preloadedLockfile = null)
    {
        var lockfile = preloadedLockfile ?? await TryReadActiveLockfileAsync(cancellationToken);
        if (lockfile is null)
        {
            return null;
        }

        try
        {
            using var handler = new HttpClientHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (req, cert, _, _) =>
                    Win32InputHelper.IsTrustedRiotLoopbackCertificate(req.RequestUri, cert)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
            using var request = new HttpRequestMessage(method, $"https://127.0.0.1:{lockfile.Port}{endpoint}");
            var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{lockfile.Password}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);

            using var response = await client.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return new RiotHttpResponse(response.IsSuccessStatusCode, (int)response.StatusCode, body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException ||
                                   ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static string? ReadSignedInUsername(string? json) =>
        ReadSignedInUsernameCore(json, depth: 0);

    internal static string? ReadSignedInRiotId(string? payload) =>
        ReadSignedInRiotIdCore(payload, depth: 0);

    private static string? ReadSignedInRiotIdCore(string? payload, int depth)
    {
        if (depth > 3 || string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        var trimmed = payload.Trim();
        if (LooksLikeJwt(trimmed))
        {
            return TryDecodeJwtPayload(trimmed) is { } jwtJson
                ? ReadSignedInRiotIdCore(jwtJson, depth + 1)
                : null;
        }

        try
        {
            using var info = JsonDocument.Parse(trimmed);
            return ReadRiotIdFromJsonElement(info.RootElement, depth);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadRiotIdFromJsonElement(JsonElement element, int depth)
    {
        if (depth > 3)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return element.GetString() is { } nested && !string.IsNullOrWhiteSpace(nested)
                ? ReadSignedInRiotIdCore(nested, depth + 1)
                : null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (TryBuildRiotIdFromObject(element, out var direct))
        {
            return direct;
        }

        if (element.TryGetProperty("acct", out var acct) && acct.ValueKind == JsonValueKind.Object &&
            TryBuildRiotIdFromObject(acct, out var acctRiotId))
        {
            return acctRiotId;
        }

        if (element.TryGetProperty("userInfo", out var userInfo))
        {
            if (userInfo.ValueKind == JsonValueKind.String)
            {
                return ReadSignedInRiotIdCore(userInfo.GetString(), depth + 1);
            }

            if (userInfo.ValueKind == JsonValueKind.Object)
            {
                return ReadRiotIdFromJsonElement(userInfo, depth + 1);
            }
        }

        return null;
    }

    private static bool TryBuildRiotIdFromObject(JsonElement obj, out string riotId)
    {
        riotId = string.Empty;
        if ((TryGetNonEmptyTrimmedString(obj, "game_name", out var gameName) ||
             TryGetNonEmptyTrimmedString(obj, "gameName", out gameName)) &&
            (TryGetNonEmptyTrimmedString(obj, "tag_line", out var tagLine) ||
             TryGetNonEmptyTrimmedString(obj, "tagLine", out tagLine)))
        {
            riotId = $"{gameName}#{tagLine}";
            return true;
        }

        return false;
    }

    private static string? ReadSignedInUsernameCore(string? payload, int depth)
    {
        if (depth > 3 || string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        var trimmed = payload.Trim();
        if (LooksLikeJwt(trimmed))
        {
            return TryDecodeJwtPayload(trimmed) is { } jwtJson
                ? ReadSignedInUsernameCore(jwtJson, depth + 1)
                : null;
        }

        try
        {
            using var info = JsonDocument.Parse(trimmed);
            return ReadUsernameFromJsonElement(info.RootElement, depth);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadUsernameFromJsonElement(JsonElement element, int depth)
    {
        if (depth > 3)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return element.GetString() is { } nested && !string.IsNullOrWhiteSpace(nested)
                ? ReadSignedInUsernameCore(nested, depth + 1)
                : null;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (TryGetNonEmptyTrimmedString(element, "preferred_username", out var preferred))
        {
            return preferred;
        }

        if (TryGetNonEmptyTrimmedString(element, "username", out var username))
        {
            return username;
        }

        if (element.TryGetProperty("userInfo", out var userInfo))
        {
            if (userInfo.ValueKind == JsonValueKind.String)
            {
                return ReadSignedInUsernameCore(userInfo.GetString(), depth + 1);
            }

            if (userInfo.ValueKind == JsonValueKind.Object)
            {
                return ReadUsernameFromJsonElement(userInfo, depth + 1);
            }
        }

        return null;
    }

    private static bool TryGetNonEmptyTrimmedString(JsonElement obj, string propertyName, out string value)
    {
        value = string.Empty;
        if (obj.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String &&
            prop.GetString() is { } raw &&
            !string.IsNullOrWhiteSpace(raw))
        {
            value = raw.Trim();
            return true;
        }

        return false;
    }

    private static bool LooksLikeJwt(string value)
    {
        if (value.StartsWith('{') || value.StartsWith('[') || value.StartsWith('"'))
        {
            return false;
        }

        var firstDot = value.IndexOf('.');
        if (firstDot <= 0)
        {
            return false;
        }

        var secondDot = value.IndexOf('.', firstDot + 1);
        if (secondDot <= firstDot + 1 || secondDot == value.Length - 1)
        {
            return false;
        }

        return value.IndexOf('.', secondDot + 1) < 0;
    }

    private static string? TryDecodeJwtPayload(string jwt)
    {
        var firstDot = jwt.IndexOf('.');
        var secondDot = jwt.IndexOf('.', firstDot + 1);
        if (firstDot <= 0 || secondDot <= firstDot + 1)
        {
            return null;
        }

        var payloadSegment = jwt[(firstDot + 1)..secondDot]
            .Replace('-', '+')
            .Replace('_', '/');

        var mod = payloadSegment.Length % 4;
        if (mod == 1)
        {
            return null;
        }

        if (mod > 0)
        {
            payloadSegment = payloadSegment.PadRight(payloadSegment.Length + (4 - mod), '=');
        }

        try
        {
            var bytes = Convert.FromBase64String(payloadSegment);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static bool IsSignedInAs(string? signedInUsername, string username) =>
        !string.IsNullOrWhiteSpace(signedInUsername) &&
        !string.IsNullOrWhiteSpace(username) &&
        string.Equals(signedInUsername.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase);

    private static GameProcessIdentity IdentifyMatch(Process process) =>
        new(process.Id, process.StartTime.ToUniversalTime());

    private static async Task TerminateProcessesAsync(
        string[] clientProcesses,
        IReadOnlyList<GameProcessIdentity> approvedMatches,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var current = Process.GetCurrentProcess();
        string[] processNames = approvedMatches.Count == 0 ? clientProcesses : [.. MatchProcesses, .. clientProcesses];
        var targets = processNames
            .SelectMany(Process.GetProcessesByName)
            .ToList();

        if (targets.Count == 0)
        {
            return;
        }

        try
        {
            foreach (var proc in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (proc.HasExited || proc.SessionId != current.SessionId) continue;
                    if (!clientProcesses.Contains(proc.ProcessName, StringComparer.OrdinalIgnoreCase) &&
                        !IdentifyMatch(proc).IsApprovedBy(approvedMatches))
                    {
                        continue;
                    }

                    // A client or bootstrapper may have spawned a new, unconfirmed game.
                    cancellationToken.ThrowIfCancellationRequested();
                    proc.Kill();
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    // It may have exited or be inaccessible. Recheck matches before signing out.
                }
            }

            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Win32InputHelper.IsAnyProcessRunning(processNames))
                {
                    break;
                }

                await Task.Delay(150, cancellationToken);
            }
        }
        finally
        {
            foreach (var proc in targets)
            {
                proc.Dispose();
            }
        }

        await Task.Delay(300, cancellationToken);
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

    private sealed class WindowsRiotAutomationBackend(Action<string> writeDiagLog) : IRiotAutomationBackend
    {
        private int _uiaPollCount;

        public DateTime UtcNow => DateTime.UtcNow;

        public IReadOnlyList<GameProcessIdentity> GetRunningMatches()
        {
            using var current = Process.GetCurrentProcess();
            var matches = new List<GameProcessIdentity>();
            foreach (var process in MatchProcesses.SelectMany(Process.GetProcessesByName))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == current.SessionId && !process.HasExited)
                        {
                            matches.Add(IdentifyMatch(process));
                        }
                    }
                    catch (Win32Exception)
                    {
                        // An unreadable start time blocks closure, even if the PID is familiar.
                        matches.Add(new GameProcessIdentity(process.Id, null));
                    }
                    catch (InvalidOperationException)
                    {
                        // Process exited while enumerating.
                    }
                }
            }

            return matches;
        }

        public bool IsGameStarted(RiotGame game) =>
            RiotClientAutomationService.IsGameStarted(game);

        public bool IsGameBootstrapping(RiotGame game) => game switch
        {
            RiotGame.LeagueOfLegends => IsGameStarted(game),
            RiotGame.Valorant => Win32InputHelper.IsAnyProcessRunning(ValorantBootstrapProcessName, ValorantProcessName),
            _ => false
        };

        public bool IsAnyRiotClientProcessRunning() =>
            Win32InputHelper.IsAnyProcessRunning(RiotClientServiceProcesses);

        public async Task<RiotSessionProbe> ProbeSessionAsync(CancellationToken cancellationToken)
        {
            var lockfile = await TryReadActiveLockfileAsync(cancellationToken);
            if (lockfile is null)
            {
                return new RiotSessionProbe(RiotSessionState.Unknown);
            }

            var primary = await TrySendRiotClientRequestAsync(
                HttpMethod.Get, "/riot-client-auth/v1/userinfo", cancellationToken, lockfile);
            if (primary is null)
            {
                return new RiotSessionProbe(RiotSessionState.Unknown);
            }

            if (primary.IsSuccessStatusCode)
            {
                var riotId = ReadSignedInRiotId(primary.Body);
                if (ReadSignedInUsername(primary.Body) is { } username)
                {
                    return new RiotSessionProbe(RiotSessionState.SignedInKnown, username, riotId);
                }

                var fallback = await TrySendRiotClientRequestAsync(
                    HttpMethod.Get, "/rso-auth/v1/authorization/userinfo", cancellationToken, lockfile);
                if (fallback is { IsSuccessStatusCode: true })
                {
                    riotId ??= ReadSignedInRiotId(fallback.Body);
                    if (ReadSignedInUsername(fallback.Body) is { } fallbackUsername)
                    {
                        return new RiotSessionProbe(RiotSessionState.SignedInKnown, fallbackUsername, riotId);
                    }
                }

                return new RiotSessionProbe(RiotSessionState.SignedInUnknown, RiotId: riotId);
            }

            var secondary = await TrySendRiotClientRequestAsync(
                HttpMethod.Get, "/rso-auth/v1/authorization/userinfo", cancellationToken, lockfile);
            if (secondary is { IsSuccessStatusCode: true })
            {
                var riotId = ReadSignedInRiotId(secondary.Body);
                return ReadSignedInUsername(secondary.Body) is { } secondaryUsername
                    ? new RiotSessionProbe(RiotSessionState.SignedInKnown, secondaryUsername, riotId)
                    : new RiotSessionProbe(RiotSessionState.SignedInUnknown, RiotId: riotId);
            }

            return new RiotSessionProbe(RiotSessionState.SignedOut);
        }

        public async Task<RiotSignOutResponse> SendSignOutAsync(CancellationToken cancellationToken)
        {
            var response = await TrySendRiotClientRequestAsync(
                HttpMethod.Delete, "/rso-auth/v1/session", cancellationToken);
            return response is null
                ? new RiotSignOutResponse(false, null)
                : new RiotSignOutResponse(response.IsSuccessStatusCode, response.StatusCode);
        }

        public Task TerminateGameProcessesAsync(IReadOnlyList<GameProcessIdentity> approvedMatches, CancellationToken cancellationToken) =>
            TerminateProcessesAsync(LeagueClientProcesses, approvedMatches, cancellationToken);

        public Task TerminateRiotClientAsync(CancellationToken cancellationToken) =>
            TerminateProcessesAsync(RiotClientServiceProcesses, [], cancellationToken);

        public void StartRiotClient(ProcessStartInfo startInfo) =>
            Process.Start(startInfo)?.Dispose();

        public IntPtr FindRiotClientWindow() =>
            Win32InputHelper.FindVisibleWindowForProcesses(RiotClientUiProcesses, "Riot Client");

        public void BringWindowToFront(IntPtr hwnd) =>
            Win32InputHelper.BringWindowToFront(hwnd);

        public void WakeAccessibility(IntPtr hwnd) =>
            Win32InputHelper.WakeChromiumAccessibility(hwnd);

        public CredentialFieldProbe ProbeLoginFields(IntPtr hwnd, bool checkManualChallenge)
        {
            _uiaPollCount++;
            try
            {
                var (userBox, passBox, totalEditsSeen) = FindCredentialInputsForWindow(hwnd);
                if (_uiaPollCount == 1 || _uiaPollCount % 6 == 0 || (userBox is not null && passBox is not null))
                {
                    writeDiagLog($"UIA poll #{_uiaPollCount}: Edit count={totalEditsSeen}, userFound={userBox is not null}, passFound={passBox is not null}.");
                }

                if (userBox is not null && passBox is not null)
                {
                    return new CredentialFieldProbe(hwnd, userBox, passBox, HasFields: true, ElevationBlocked: false, ManualChallenge: false);
                }

                if (checkManualChallenge &&
                    AutomationElement.FromHandle(hwnd) is { } root &&
                    ContainsAny(CollectVisibleText(root), ManualChallengeHints))
                {
                    return new CredentialFieldProbe(hwnd, null, null, HasFields: false, ElevationBlocked: false, ManualChallenge: true);
                }
            }
            catch (UnauthorizedAccessException)
            {
                return new CredentialFieldProbe(hwnd, null, null, HasFields: false, ElevationBlocked: true, ManualChallenge: false);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                return new CredentialFieldProbe(hwnd, null, null, HasFields: false, ElevationBlocked: true, ManualChallenge: false);
            }
            catch
            {
                // UIA tree may still be initializing inside Electron/Chromium.
            }

            return new CredentialFieldProbe(hwnd, null, null, HasFields: false, ElevationBlocked: false, ManualChallenge: false);
        }

        public async Task FillAndSubmitAsync(
            IntPtr hwnd,
            AutomationElement? usernameBox,
            AutomationElement? passwordBox,
            string username,
            string password,
            CancellationToken cancellationToken)
        {
            if (usernameBox is null || passwordBox is null)
            {
                var (freshUser, freshPass, _) = FindCredentialInputsForWindow(hwnd);
                usernameBox ??= freshUser;
                passwordBox ??= freshPass;
                if (usernameBox is null || passwordBox is null)
                {
                    throw new InvalidOperationException("Riot Client login fields were not detected.");
                }
            }

            await RiotClientAutomationService.FillAndSubmitAsync(hwnd, usernameBox, passwordBox, username, password, cancellationToken);
        }

        public Task<LoginResult> MonitorPostSubmitAsync(
            RiotGame game,
            IntPtr hwnd,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            RiotClientAutomationService.MonitorPostSubmitAsync(game, hwnd, timeout, cancellationToken);

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
            delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, cancellationToken);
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
