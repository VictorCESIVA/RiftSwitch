using System.IO;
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
    private bool _isLiveConnected;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _canMoveUp;

    [ObservableProperty]
    private bool _canMoveDown;

    public AccountItemViewModel(AccountRecord record, LocalizationService localization, bool isActive, bool isLastUsed)
        : this(record, localization, isActive, isLastUsed, isLiveConnected: false)
    {
    }

    public AccountItemViewModel(
        AccountRecord record,
        LocalizationService localization,
        bool isActive,
        bool isLastUsed,
        bool isLiveConnected)
    {
        _record = record;
        _localization = localization;
        _isActive = isActive;
        _isLastUsed = isLastUsed;
        _isLiveConnected = isLiveConnected;
    }

    partial void OnIsActiveChanged(bool value) => OnPropertyChanged(nameof(ShowActiveBadge));

    partial void OnIsLiveConnectedChanged(bool value) => OnPropertyChanged(nameof(ShowActiveBadge));

    public Guid Id => Record.Id;
    public string Alias => Record.Alias;
    public string Username => Record.Username;
    public string RiotId => Record.RiotId;
    public bool HasRiotId => !string.IsNullOrWhiteSpace(Record.RiotId);
    public string RiotIdDisplay => HasRiotId
        ? Record.RiotId
        : _localization.GetString(IsLeague ? "LabelNoRiotId" : "LabelNoRiotIdValorant");
    public bool IsLeague => Record.Game == RiotGame.LeagueOfLegends;
    public bool CanRefreshRank => IsLeague || (Record.Game == RiotGame.Valorant && HasRiotId);
    public string GameDisplayName => IsLeague ? "League of Legends" : "VALORANT";
    public string GameBadgeText => IsLeague ? $"LoL · {RegionCode}" : GameDisplayName;
    public LoLRegion Region => Record.Region;
    public string RegionCode => IsLeague ? LoLRegionMetadata.Get(Record.Region).Code : string.Empty;
    public string Note => Record.Note;
    public bool HasNote => !string.IsNullOrWhiteSpace(Record.Note);
    public bool HasOpGgProfile => (IsLeague || Record.Game == RiotGame.Valorant) && HasRiotId;
    public string OpGgUrl => IsLeague
        ? LoLRegionMetadata.GetOpGgUrl(Record.Region, Record.RiotId)
        : Record.Game == RiotGame.Valorant ? ValorantOpGg.GetProfileUrl(Record.RiotId) : string.Empty;

    /// <summary>
    /// Avoids displaying a redundant ACTIVE pill right next to the green LIVE pill when connected in League Client.
    /// </summary>
    public bool ShowActiveBadge => IsActive && !IsLiveConnected;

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

    private RankSnapshot? LeagueRank => IsLeague ? Record.RankSnapshot : null;

    public string? CachedIconPath => Record.RankSnapshot?.CachedIconPath;
    public bool HasCachedIcon => !string.IsNullOrWhiteSpace(CachedIconPath) && File.Exists(CachedIconPath);

    public bool HasLevel => Record.RankSnapshot?.SummonerLevel is > 0;
    public string SummonerLevelText => HasLevel
        ? $"{_localization.GetString("LabelLevelPrefix")} {Record.RankSnapshot!.SummonerLevel}"
        : string.Empty;

    public QueueRank? SoloQueue => LeagueRank?.SoloQueue;
    public bool HasSoloRank => SoloQueue is { IsRanked: true };
    public string SoloTier => SoloQueue?.Tier ?? "UNRANKED";
    public string SoloRankText => HasSoloRank
        ? SoloQueue!.FormattedRank
        : _localization.GetString("LabelUnranked");

    public ValorantRank? ValorantRank => !IsLeague ? Record.RankSnapshot?.ValorantRank : null;
    public bool HasValorantRank => ValorantRank is not null;
    public string ValorantRankText => ValorantRank switch
    {
        null => string.Empty,
        { TierId: 0 } => _localization.GetString("LabelUnranked"),
        { Rating: int rating } rank => $"{rank.TierName} · {rating} RR",
        var rank => rank.TierName
    };

    public bool HasPrimaryRank => HasSoloRank || HasValorantRank;
    public string PrimaryRankText => IsLeague ? SoloRankText : ValorantRankText;

    public int WinRatePercent => SoloQueue is { TotalGames: > 0 } ? SoloQueue.WinRatePercent : 0;
    public bool HasWinRate => SoloQueue is { TotalGames: > 0 };
    public string SoloWinLossOnlyText => SoloQueue is { TotalGames: > 0 }
        ? $"{SoloQueue.Wins}W / {SoloQueue.Losses}L"
        : string.Empty;
    public string SoloWinRateText => SoloQueue is { TotalGames: > 0 }
        ? $"{SoloQueue.WinRatePercent}%"
        : string.Empty;

    public RankSource RankSource => IsLeague || HasValorantRank
        ? Record.RankSnapshot?.Source ?? RankSource.None
        : RankSource.None;
    public bool HasRankSource => RankSource != RankSource.None;

    public QueueRank? FlexQueue => LeagueRank?.FlexQueue;
    public bool HasFlexRank => FlexQueue is { IsRanked: true };
    public string FlexTier => FlexQueue?.Tier ?? "UNRANKED";
    public string FlexRankText => HasFlexRank
        ? $"{_localization.GetString("LabelFlex")}: {FlexQueue!.ShortRank}"
        : string.Empty;

    public string LastUpdatedText
    {
        get
        {
            var updated = IsLeague || HasValorantRank ? Record.RankSnapshot?.LastUpdatedUtc : null;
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

    public void NotifyRelativeTimeChanged() => OnPropertyChanged(nameof(LastUpdatedText));

    public void RefreshBindings()
    {
        OnPropertyChanged(nameof(Alias));
        OnPropertyChanged(nameof(Username));
        OnPropertyChanged(nameof(RiotId));
        OnPropertyChanged(nameof(HasRiotId));
        OnPropertyChanged(nameof(RiotIdDisplay));
        OnPropertyChanged(nameof(IsLeague));
        OnPropertyChanged(nameof(CanRefreshRank));
        OnPropertyChanged(nameof(GameDisplayName));
        OnPropertyChanged(nameof(GameBadgeText));
        OnPropertyChanged(nameof(Region));
        OnPropertyChanged(nameof(RegionCode));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(HasOpGgProfile));
        OnPropertyChanged(nameof(OpGgUrl));
        OnPropertyChanged(nameof(ShowActiveBadge));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(CachedIconPath));
        OnPropertyChanged(nameof(HasCachedIcon));
        OnPropertyChanged(nameof(HasLevel));
        OnPropertyChanged(nameof(SummonerLevelText));
        OnPropertyChanged(nameof(SoloQueue));
        OnPropertyChanged(nameof(HasSoloRank));
        OnPropertyChanged(nameof(SoloTier));
        OnPropertyChanged(nameof(SoloRankText));
        OnPropertyChanged(nameof(ValorantRank));
        OnPropertyChanged(nameof(HasValorantRank));
        OnPropertyChanged(nameof(ValorantRankText));
        OnPropertyChanged(nameof(HasPrimaryRank));
        OnPropertyChanged(nameof(PrimaryRankText));
        OnPropertyChanged(nameof(WinRatePercent));
        OnPropertyChanged(nameof(HasWinRate));
        OnPropertyChanged(nameof(SoloWinLossOnlyText));
        OnPropertyChanged(nameof(SoloWinRateText));
        OnPropertyChanged(nameof(RankSource));
        OnPropertyChanged(nameof(HasRankSource));
        OnPropertyChanged(nameof(FlexQueue));
        OnPropertyChanged(nameof(HasFlexRank));
        OnPropertyChanged(nameof(FlexTier));
        OnPropertyChanged(nameof(FlexRankText));
        OnPropertyChanged(nameof(LastUpdatedText));
    }
}
