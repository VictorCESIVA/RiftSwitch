using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;

namespace RiftSwitch.ViewModels;

public sealed record ActiveSessionPrefill(
    string? Username,
    string? RiotId,
    bool IsLeagueRunning,
    bool IsValorantRunning);

public sealed partial class AccountEditorViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly ISecretProtector _protector;
    private readonly AccountRecord? _existing;
    private readonly Func<CancellationToken, Task<ActiveSessionPrefill?>>? _probeActiveSession;
    private string? _identityAlias;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaskAlias))]
    private string _alias = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaskAlias))]
    private string _username = string.Empty;

    [ObservableProperty]
    private bool _showUsername = true;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _showPassword;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaskAlias))]
    private string _riotId = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(SelectedGame),
        nameof(ShowLeagueRegion),
        nameof(ShowDefaultGameSelector),
        nameof(ShowLeagueMainOption))]
    private bool _isLeagueEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(SelectedGame),
        nameof(ShowDefaultGameSelector))]
    private bool _isValorantEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedGame))]
    private RiotGame _defaultGame;

    [ObservableProperty]
    private RegionInfo _selectedRegion;

    [ObservableProperty]
    private string _note = string.Empty;

    [ObservableProperty]
    private string _tagsText = string.Empty;

    [ObservableProperty]
    private bool _isFavorite;

    [ObservableProperty]
    private bool _isLeagueMain;

    [ObservableProperty]
    private bool _isDetectingSession;

    [ObservableProperty]
    private string _sessionDetectFeedback = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public AccountEditorViewModel(
        LocalizationService localization,
        ISecretProtector protector,
        AccountRecord? existing = null,
        Func<CancellationToken, Task<ActiveSessionPrefill?>>? probeActiveSession = null,
        bool isStreamerMode = false)
    {
        _localization = localization;
        _protector = protector;
        _existing = existing;
        _probeActiveSession = probeActiveSession;

        if (existing is not null)
        {
            var enabled = existing.GetEnabledGames();
            _isLeagueEnabled = enabled.Contains(RiotGame.LeagueOfLegends);
            _isValorantEnabled = enabled.Contains(RiotGame.Valorant);
            _defaultGame = existing.Game;
            Alias = existing.Alias;
            Username = existing.Username;
            RiotId = existing.RiotId;
            if (StreamerMode.IsIdentityAlias(existing))
            {
                _identityAlias = Alias;
            }
            Note = existing.Note;
            TagsText = string.Join(", ", existing.Tags);
            IsFavorite = existing.IsFavorite;
            IsLeagueMain = existing.IsLeagueMain;
        }
        else
        {
            _isLeagueEnabled = true;
            _isValorantEnabled = false;
            _defaultGame = RiotGame.LeagueOfLegends;
        }

        _showUsername = !isStreamerMode;
        IsStreamerMode = isStreamerMode;

        Regions = LoLRegionMetadata.All;
        _selectedRegion = LoLRegionMetadata.Get(existing?.Region ?? LoLRegion.EUW);
    }

    public bool IsEditMode => _existing is not null;
    public bool IsStreamerMode { get; }
    // Keep an automatically filled alias hidden even when the user edits its source.
    private bool KeepsIdentityAlias => _identityAlias is not null &&
        string.Equals(Alias?.Trim(), _identityAlias.Trim(), StringComparison.OrdinalIgnoreCase);
    public bool MaskAlias => IsStreamerMode && !string.IsNullOrWhiteSpace(Alias) &&
        (KeepsIdentityAlias || StreamerMode.IsIdentityAlias(Alias, Username, RiotId));
    public bool CanPrefillSession => _probeActiveSession is not null;
    public string WindowTitle => _localization.GetString(IsEditMode ? "EditorEditTitle" : "EditorAddTitle");
    public IReadOnlyList<RegionInfo> Regions { get; }
    public bool ShowLeagueRegion => IsLeagueEnabled;
    public bool ShowDefaultGameSelector => IsLeagueEnabled && IsValorantEnabled;
    public bool ShowLeagueMainOption => IsLeagueEnabled;
    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);
    public bool HasSessionDetectFeedback => !string.IsNullOrWhiteSpace(SessionDetectFeedback);

    /// <summary>
    /// Compatibility property for single-game consumers and tests.
    /// Setting it selects that game exclusively and marks it as the default game.
    /// </summary>
    public RiotGame SelectedGame
    {
        get => DefaultGame;
        set
        {
            IsLeagueEnabled = value == RiotGame.LeagueOfLegends;
            IsValorantEnabled = value == RiotGame.Valorant;
            DefaultGame = value;
        }
    }

    partial void OnIsLeagueEnabledChanged(bool value)
    {
        if (value && !IsValorantEnabled)
        {
            DefaultGame = RiotGame.LeagueOfLegends;
        }
        else if (!value && IsValorantEnabled)
        {
            DefaultGame = RiotGame.Valorant;
        }

        if (!value)
        {
            IsLeagueMain = false;
        }
    }

    partial void OnIsValorantEnabledChanged(bool value)
    {
        if (value && !IsLeagueEnabled)
        {
            DefaultGame = RiotGame.Valorant;
        }
        else if (!value && IsLeagueEnabled)
        {
            DefaultGame = RiotGame.LeagueOfLegends;
        }
    }

    partial void OnValidationErrorChanged(string value) =>
        OnPropertyChanged(nameof(HasValidationError));

    partial void OnSessionDetectFeedbackChanged(string value) =>
        OnPropertyChanged(nameof(HasSessionDetectFeedback));

    [RelayCommand]
    private async Task PrefillFromActiveSessionAsync()
    {
        if (_probeActiveSession is null || IsDetectingSession)
        {
            return;
        }

        IsDetectingSession = true;
        SessionDetectFeedback = string.Empty;
        try
        {
            var prefill = await _probeActiveSession(CancellationToken.None);
            if (prefill is null ||
                (string.IsNullOrWhiteSpace(prefill.Username) && string.IsNullOrWhiteSpace(prefill.RiotId)))
            {
                SessionDetectFeedback = _localization.GetString("StatusSessionNotDetected");
                return;
            }

            if (string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(prefill.Username))
            {
                Username = prefill.Username;
            }

            if (string.IsNullOrWhiteSpace(RiotId) && !string.IsNullOrWhiteSpace(prefill.RiotId))
            {
                RiotId = prefill.RiotId;
            }

            if (string.IsNullOrWhiteSpace(Alias))
            {
                _identityAlias = LoLRegionMetadata.TrySplitRiotId(prefill.RiotId, out var gameName, out _)
                    ? gameName
                    : prefill.Username;
                if (!string.IsNullOrWhiteSpace(_identityAlias))
                {
                    Alias = _identityAlias;
                }
            }

            if (prefill.IsLeagueRunning && prefill.IsValorantRunning)
            {
                IsLeagueEnabled = true;
                IsValorantEnabled = true;
            }
            else if (prefill.IsValorantRunning && !IsEditMode)
            {
                IsValorantEnabled = true;
                if (!prefill.IsLeagueRunning)
                {
                    IsLeagueEnabled = false;
                    DefaultGame = RiotGame.Valorant;
                }
            }
            else if (prefill.IsLeagueRunning && !IsEditMode)
            {
                IsLeagueEnabled = true;
            }

            SessionDetectFeedback = _localization.GetString("StatusSessionPrefilled");
        }
        finally
        {
            IsDetectingSession = false;
        }
    }

    public AccountRecord? TryBuildRecord()
    {
        if (!IsLeagueEnabled && !IsValorantEnabled)
        {
            ValidationError = _localization.GetString("ErrGameRequired");
            return null;
        }

        var alias = Alias.Trim();
        var username = Username.Trim();
        var riotId = RiotId.Trim();
        var note = Note.Trim();

        if (string.IsNullOrWhiteSpace(alias))
        {
            ValidationError = _localization.GetString("ErrAliasRequired");
            return null;
        }

        if (string.IsNullOrWhiteSpace(username))
        {
            ValidationError = _localization.GetString("ErrUsernameRequired");
            return null;
        }

        if (!IsEditMode && string.IsNullOrEmpty(Password))
        {
            ValidationError = _localization.GetString("ErrPasswordRequired");
            return null;
        }

        if (!string.IsNullOrWhiteSpace(riotId) &&
            !LoLRegionMetadata.TrySplitRiotId(riotId, out _, out _))
        {
            ValidationError = _localization.GetString("ErrRiotIdInvalid");
            return null;
        }

        ValidationError = string.Empty;

        var protectedPassword = string.IsNullOrEmpty(Password) && _existing is not null
            ? _existing.ProtectedPasswordBase64
            : _protector.Protect(Password);

        var record = _existing?.Clone() ?? new AccountRecord();
        var riotIdChanged = _existing is not null &&
                            !string.Equals(_existing.RiotId, riotId, StringComparison.OrdinalIgnoreCase);
        var regionChanged = _existing is not null &&
                            IsLeagueEnabled &&
                            _existing.Region != SelectedRegion.Region;

        record.Alias = alias;
        record.AliasWasIdentity = KeepsIdentityAlias;
        record.Username = username;
        record.ProtectedPasswordBase64 = protectedPassword;
        record.SetEnabledGames(IsLeagueEnabled, IsValorantEnabled, DefaultGame);
        record.RiotId = riotId;
        record.Region = SelectedRegion.Region;
        record.Note = note;
        record.Tags = AccountRecord.NormalizeTags(TagsText.Split(',', StringSplitOptions.RemoveEmptyEntries));
        record.IsFavorite = IsFavorite;
        record.IsLeagueMain = IsLeagueEnabled && IsLeagueMain;

        if (riotIdChanged)
        {
            record.RankSnapshot = null;
        }
        else if (record.RankSnapshot is not null)
        {
            if (!IsLeagueEnabled || regionChanged)
            {
                record.RankSnapshot.SoloQueue = null;
                record.RankSnapshot.FlexQueue = null;
                record.RankSnapshot.SoloLpDelta = null;
                record.RankSnapshot.LastUpdatedUtc = null;
                record.RankSnapshot.Source = RankSource.None;
            }

            if (!IsValorantEnabled)
            {
                record.RankSnapshot.ValorantRank = null;
                record.RankSnapshot.ValorantRatingDelta = null;
                record.RankSnapshot.ValorantLastUpdatedUtc = null;
                record.RankSnapshot.ValorantSource = RankSource.None;
            }

            if (record.RankSnapshot.SoloQueue is null &&
                record.RankSnapshot.FlexQueue is null &&
                record.RankSnapshot.ValorantRank is null)
            {
                record.RankSnapshot = null;
            }
        }

        return record;
    }
}
