using CommunityToolkit.Mvvm.ComponentModel;
using RiftSwitch.Localization;
using RiftSwitch.Models;

namespace RiftSwitch.ViewModels;

public sealed partial class AccountItemViewModel : ObservableObject
{
    private readonly LocalizationService _localization;

    [ObservableProperty]
    private AccountRecord _record;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isLastUsed;

    [ObservableProperty]
    private bool _isRefreshing;

    public AccountItemViewModel(AccountRecord record, LocalizationService localization, bool isActive, bool isLastUsed)
    {
        _record = record;
        _localization = localization;
        _isActive = isActive;
        _isLastUsed = isLastUsed;
    }

    public Guid Id => Record.Id;
    public string Alias => Record.Alias;
    public string Username => Record.Username;
    public string RiotId => Record.RiotId;
    public bool HasRiotId => !string.IsNullOrWhiteSpace(Record.RiotId);
    public string RiotIdDisplay => HasRiotId ? Record.RiotId : _localization.GetString("LabelNoRiotId");
    public LoLRegion Region => Record.Region;
    public string RegionCode => LoLRegionMetadata.Get(Record.Region).Code;
    public string Note => Record.Note;
    public bool HasNote => !string.IsNullOrWhiteSpace(Record.Note);
    public string OpGgUrl => LoLRegionMetadata.GetOpGgUrl(Record.Region, Record.RiotId);

    public string Initials
    {
        get
        {
            var src = string.IsNullOrWhiteSpace(Record.Alias) ? Record.Username : Record.Alias;
            if (string.IsNullOrWhiteSpace(src))
            {
                return "?";
            }

            var parts = src.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2
                ? $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}"
                : src[..Math.Min(2, src.Length)].ToUpperInvariant();
        }
    }

    public string? CachedIconPath => Record.RankSnapshot?.CachedIconPath;
    public bool HasCachedIcon => !string.IsNullOrWhiteSpace(CachedIconPath);

    public bool HasLevel => Record.RankSnapshot?.SummonerLevel is > 0;
    public string SummonerLevelText => HasLevel
        ? $"{_localization.GetString("LabelLevelPrefix")} {Record.RankSnapshot!.SummonerLevel}"
        : string.Empty;

    public QueueRank? SoloQueue => Record.RankSnapshot?.SoloQueue;
    public bool HasSoloRank => SoloQueue is { IsRanked: true };
    public string SoloTier => SoloQueue?.Tier ?? "UNRANKED";
    public string SoloRankText => HasSoloRank
        ? SoloQueue!.FormattedRank
        : _localization.GetString("LabelUnranked");

    public string SoloWinLossText => SoloQueue is { TotalGames: > 0 }
        ? $"{SoloQueue.Wins}W / {SoloQueue.Losses}L ({SoloQueue.WinRatePercent}%)"
        : string.Empty;
    public bool HasSoloWinLoss => !string.IsNullOrWhiteSpace(SoloWinLossText);

    public QueueRank? FlexQueue => Record.RankSnapshot?.FlexQueue;
    public bool HasFlexRank => FlexQueue is { IsRanked: true };
    public string FlexTier => FlexQueue?.Tier ?? "UNRANKED";
    public string FlexRankText => HasFlexRank
        ? $"{_localization.GetString("LabelFlex")}: {FlexQueue!.ShortRank}"
        : string.Empty;

    public string LastUpdatedText
    {
        get
        {
            var updated = Record.RankSnapshot?.LastUpdatedUtc;
            if (!updated.HasValue)
            {
                return _localization.GetString("LabelUpdatedNever");
            }

            var age = DateTimeOffset.UtcNow - updated.Value;
            if (age.TotalMinutes < 1)
            {
                return _localization.GetString("LabelUpdatedJustNow");
            }
            if (age.TotalHours < 1)
            {
                return _localization.GetString("LabelUpdatedMinutes", Math.Max(1, (int)age.TotalMinutes));
            }
            if (age.TotalDays < 1)
            {
                return _localization.GetString("LabelUpdatedHours", Math.Max(1, (int)age.TotalHours));
            }
            return _localization.GetString("LabelUpdatedDays", Math.Max(1, (int)age.TotalDays));
        }
    }

    public void UpdateRecord(AccountRecord updated, bool isActive, bool isLastUsed)
    {
        Record = updated;
        IsActive = isActive;
        IsLastUsed = isLastUsed;
        RefreshBindings();
    }

    public void RefreshBindings()
    {
        OnPropertyChanged(nameof(Alias));
        OnPropertyChanged(nameof(Username));
        OnPropertyChanged(nameof(RiotId));
        OnPropertyChanged(nameof(HasRiotId));
        OnPropertyChanged(nameof(RiotIdDisplay));
        OnPropertyChanged(nameof(Region));
        OnPropertyChanged(nameof(RegionCode));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(OpGgUrl));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(CachedIconPath));
        OnPropertyChanged(nameof(HasCachedIcon));
        OnPropertyChanged(nameof(HasLevel));
        OnPropertyChanged(nameof(SummonerLevelText));
        OnPropertyChanged(nameof(SoloQueue));
        OnPropertyChanged(nameof(HasSoloRank));
        OnPropertyChanged(nameof(SoloTier));
        OnPropertyChanged(nameof(SoloRankText));
        OnPropertyChanged(nameof(SoloWinLossText));
        OnPropertyChanged(nameof(HasSoloWinLoss));
        OnPropertyChanged(nameof(FlexQueue));
        OnPropertyChanged(nameof(HasFlexRank));
        OnPropertyChanged(nameof(FlexTier));
        OnPropertyChanged(nameof(FlexRankText));
        OnPropertyChanged(nameof(LastUpdatedText));
    }
}
