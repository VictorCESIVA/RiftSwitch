using CommunityToolkit.Mvvm.ComponentModel;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;

namespace RiftSwitch.ViewModels;

public sealed partial class AccountEditorViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly ISecretProtector _protector;
    private readonly AccountRecord? _existing;

    [ObservableProperty]
    private string _alias = string.Empty;

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _showPassword;

    [ObservableProperty]
    private string _riotId = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLeagueRegion))]
    private RiotGame _selectedGame;

    [ObservableProperty]
    private RegionInfo _selectedRegion;

    [ObservableProperty]
    private string _note = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public AccountEditorViewModel(
        LocalizationService localization,
        ISecretProtector protector,
        AccountRecord? existing = null)
    {
        _localization = localization;
        _protector = protector;
        _existing = existing;

        _selectedGame = existing?.Game ?? RiotGame.LeagueOfLegends;
        Regions = LoLRegionMetadata.All;
        _selectedRegion = LoLRegionMetadata.Get(existing?.Region ?? LoLRegion.EUW);

        if (existing is not null)
        {
            Alias = existing.Alias;
            Username = existing.Username;
            RiotId = existing.RiotId;
            Note = existing.Note;
        }
    }

    public bool IsEditMode => _existing is not null;
    public string WindowTitle => _localization.GetString(IsEditMode ? "EditorEditTitle" : "EditorAddTitle");
    public IReadOnlyList<RegionInfo> Regions { get; }
    public bool ShowLeagueRegion => SelectedGame == RiotGame.LeagueOfLegends;
    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    partial void OnValidationErrorChanged(string value) =>
        OnPropertyChanged(nameof(HasValidationError));

    public AccountRecord? TryBuildRecord()
    {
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
        record.Alias = alias;
        record.Username = username;
        record.ProtectedPasswordBase64 = protectedPassword;
        if (record.Game != SelectedGame ||
            !string.Equals(record.RiotId, riotId, StringComparison.OrdinalIgnoreCase) ||
            (ShowLeagueRegion && record.Region != SelectedRegion.Region))
        {
            record.RankSnapshot = null;
        }
        record.RiotId = riotId;
        record.Game = SelectedGame;
        record.Region = SelectedRegion.Region;
        record.Note = note;

        return record;
    }
}
