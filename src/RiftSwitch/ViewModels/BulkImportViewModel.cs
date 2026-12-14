using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Services;

namespace RiftSwitch.ViewModels;

public sealed partial class BulkImportPreviewItem(
    BulkImportParsedRow row,
    LocalizationService localization) : ObservableObject
{
    public BulkImportParsedRow Row { get; } = row;
    public int LineNumber => Row.LineNumber;
    public string RawPreview => Row.RawPreview;
    public string Alias => Row.Alias;
    public string Username => Row.Username;
    public string RiotId => Row.RiotId;
    public BulkImportRowStatus Status => Row.Status;

    public string StatusText => Row.Status switch
    {
        BulkImportRowStatus.New => localization.GetString("BulkStatusNew"),
        BulkImportRowStatus.DuplicateUsername => localization.GetString("BulkStatusDuplicate", Row.ExistingAlias ?? Row.Username),
        _ => Row.ErrorResourceKey is { } key
            ? localization.GetString(key)
            : localization.GetString("ErrBulkLineInvalid")
    };
}

public sealed partial class BulkImportViewModel : ObservableObject
{
    private readonly LocalizationService _localization;
    private readonly IReadOnlyList<AccountRecord> _existingAccounts;

    [ObservableProperty]
    private string _rawText = string.Empty;

    [ObservableProperty]
    private string _loadedFilePath = string.Empty;

    [ObservableProperty]
    private bool _strictUserPassColon;

    [ObservableProperty]
    private bool _enableLeague = true;

    [ObservableProperty]
    private bool _enableValorant;

    [ObservableProperty]
    private RiotGame _defaultGame = RiotGame.LeagueOfLegends;

    [ObservableProperty]
    private RegionInfo _selectedRegion;

    [ObservableProperty]
    private string _batchTag = string.Empty;

    [ObservableProperty]
    private BulkDuplicatePolicy _duplicatePolicy = BulkDuplicatePolicy.Skip;

    [ObservableProperty]
    private int _newCount;

    [ObservableProperty]
    private int _duplicateCount;

    [ObservableProperty]
    private int _invalidCount;

    public ObservableCollection<BulkImportPreviewItem> PreviewItems { get; } = [];
    public IReadOnlyList<BulkImportParsedRow> ParsedRows { get; private set; } = [];
    public IReadOnlyList<RegionInfo> Regions { get; }

    public BulkImportViewModel(
        LocalizationService localization,
        IReadOnlyList<AccountRecord> existingAccounts)
    {
        _localization = localization;
        _existingAccounts = existingAccounts;
        Regions = LoLRegionMetadata.All;
        _selectedRegion = LoLRegionMetadata.Get(LoLRegion.EUW);
    }

    public bool ShowLeagueRegion => EnableLeague;
    public bool ShowDefaultGameSelector => EnableLeague && EnableValorant;
    public bool HasLoadedFile => !string.IsNullOrWhiteSpace(LoadedFilePath);
    public bool HasAnyPreview => PreviewItems.Count > 0;
    public bool CanImport => (EnableLeague || EnableValorant) &&
        (NewCount > 0 || (DuplicatePolicy == BulkDuplicatePolicy.UpdatePassword && DuplicateCount > 0));

    public string PreviewSummaryText =>
        _localization.GetString("BulkImportPreviewSummary", NewCount, DuplicateCount, InvalidCount);

    partial void OnRawTextChanged(string value) => RecomputePreview();
    partial void OnStrictUserPassColonChanged(bool value) => RecomputePreview();

    partial void OnLoadedFilePathChanged(string value) => OnPropertyChanged(nameof(HasLoadedFile));

    partial void OnEnableLeagueChanged(bool value)
    {
        if (value && !EnableValorant) DefaultGame = RiotGame.LeagueOfLegends;
        else if (!value && EnableValorant) DefaultGame = RiotGame.Valorant;
        OnPropertyChanged(nameof(ShowLeagueRegion));
        OnPropertyChanged(nameof(ShowDefaultGameSelector));
        OnPropertyChanged(nameof(CanImport));
    }

    partial void OnEnableValorantChanged(bool value)
    {
        if (value && !EnableLeague) DefaultGame = RiotGame.Valorant;
        else if (!value && EnableLeague) DefaultGame = RiotGame.LeagueOfLegends;
        OnPropertyChanged(nameof(ShowDefaultGameSelector));
        OnPropertyChanged(nameof(CanImport));
    }

    partial void OnDuplicatePolicyChanged(BulkDuplicatePolicy value)
    {
        OnPropertyChanged(nameof(IsSkipDuplicates));
        OnPropertyChanged(nameof(IsUpdateDuplicatePasswords));
        OnPropertyChanged(nameof(CanImport));
    }

    public bool IsSkipDuplicates
    {
        get => DuplicatePolicy == BulkDuplicatePolicy.Skip;
        set
        {
            if (value) DuplicatePolicy = BulkDuplicatePolicy.Skip;
        }
    }

    public bool IsUpdateDuplicatePasswords
    {
        get => DuplicatePolicy == BulkDuplicatePolicy.UpdatePassword;
        set
        {
            if (value) DuplicatePolicy = BulkDuplicatePolicy.UpdatePassword;
        }
    }

    [RelayCommand]
    private void ClearText()
    {
        RawText = string.Empty;
        LoadedFilePath = string.Empty;
    }

    public void RecomputePreview()
    {
        var parsed = BulkImportParser.Parse(RawText, _existingAccounts, StrictUserPassColon);
        ParsedRows = parsed;

        PreviewItems.Clear();
        var newCount = 0;
        var dupCount = 0;
        var invalidCount = 0;
        foreach (var row in parsed)
        {
            switch (row.Status)
            {
                case BulkImportRowStatus.New:
                    newCount++;
                    break;
                case BulkImportRowStatus.DuplicateUsername:
                    dupCount++;
                    break;
                default:
                    invalidCount++;
                    break;
            }

            PreviewItems.Add(new BulkImportPreviewItem(row, _localization));
        }

        NewCount = newCount;
        DuplicateCount = dupCount;
        InvalidCount = invalidCount;

        OnPropertyChanged(nameof(HasAnyPreview));
        OnPropertyChanged(nameof(PreviewSummaryText));
        OnPropertyChanged(nameof(CanImport));
    }
}
