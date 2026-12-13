using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using RiftSwitch.Localization;
using RiftSwitch.Models;

namespace RiftSwitch.ViewModels;

public enum AccountStatus { None, LastUsed, Live }

public sealed partial class AccountItemViewModel(AccountRecord record, LocalizationService localization) : ObservableObject
{
    public AccountRecord Record { get; } = record;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLiveConnected), nameof(IsLastUsed), nameof(StatusLabel))]
    private AccountStatus _status;

    public string StatusLabel => Status switch
    {
        AccountStatus.Live => localization.GetString("BadgeLive"),
        AccountStatus.LastUsed => localization.GetString("BadgeLastUsed"),
        _ => string.Empty
    };

    public bool IsLiveConnected => Status == AccountStatus.Live;
    public bool IsLastUsed => Status == AccountStatus.LastUsed;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _canMoveUp;

    [ObservableProperty]
    private bool _canMoveDown;

    public Guid Id => Record.Id;
    public string Alias => Record.Alias;
    public string RiotId => Record.RiotId;
    public bool HasRiotId => !string.IsNullOrWhiteSpace(Record.RiotId);
    public string RiotIdDisplay => HasRiotId
        ? Record.RiotId
        : localization.GetString("LabelNoRiotId");
    public bool IsLeague => Record.Game == RiotGame.LeagueOfLegends;
    public bool CanRefreshRank => (IsLeague || Record.Game == RiotGame.Valorant) && LoLRegionMetadata.TrySplitRiotId(RiotId, out _, out _);
    public string GameDisplayName => IsLeague ? "League of Legends" : "VALORANT";
    public string GameBadgeText => IsLeague ? $"LoL · {RegionCode}" : GameDisplayName;
    public string RegionCode => IsLeague ? LoLRegionMetadata.Get(Record.Region).Code : string.Empty;
    public string Note => Record.Note;
    public bool HasOpGgProfile => CanRefreshRank;
    public string OpGgUrl => IsLeague
        ? LoLRegionMetadata.GetOpGgUrl(Record.Region, Record.RiotId)
        : Record.Game == RiotGame.Valorant ? ValorantOpGg.GetProfileUrl(Record.RiotId) : string.Empty;

    public bool Matches(string query) =>
        query.Length == 0 ||
        Alias.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        RiotId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Note.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        GameDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        GameBadgeText.Contains(query, StringComparison.OrdinalIgnoreCase);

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
        ? $"{localization.GetString("LabelLevelPrefix")} {Record.RankSnapshot!.SummonerLevel}"
        : string.Empty;

    public QueueRank? SoloQueue => LeagueRank?.SoloQueue;
    public bool HasSoloRank => SoloQueue is { IsRanked: true };
    public string SoloTier => SoloQueue?.Tier ?? "UNRANKED";
    public string SoloRankText => SoloQueue switch
    {
        null => localization.GetString("LabelUpdatedNever"),
        { IsRanked: true } solo => solo.FormattedRank,
        _ => localization.GetString("LabelUnranked")
    };

    public ValorantRank? ValorantRank => !IsLeague ? Record.RankSnapshot?.ValorantRank : null;
    public bool HasValorantRank => ValorantRank is not null;
    public string ValorantRankText => ValorantRank switch
    {
        null => string.Empty,
        { TierId: 0 } => localization.GetString("LabelUnranked"),
        { Rating: int rating } rank => $"{rank.TierName} · {rating} RR",
        var rank => rank.TierName
    };

    public string QuickSwitchDetail => HasRankData ? PrimaryRankText : RiotIdDisplay;
    public bool HasRankData => SoloQueue is not null || HasFlexRank || HasValorantRank;
    public bool HasPrimaryRank => HasSoloRank || HasValorantRank;
    public string PrimaryRankText => IsLeague ? SoloRankText : ValorantRankText;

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

    public QueueRank? FlexQueue => LeagueRank?.FlexQueue;
    public bool HasFlexRank => FlexQueue is { IsRanked: true };
    public string FlexTier => FlexQueue?.Tier ?? "UNRANKED";
    public string FlexRankText => HasFlexRank
        ? $"{localization.GetString("LabelFlex")}: {FlexQueue!.ShortRank}"
        : string.Empty;

    public string LastUpdatedText
    {
        get
        {
            var updated = IsLeague || HasValorantRank ? Record.RankSnapshot?.LastUpdatedUtc : null;
            if (!updated.HasValue)
            {
                return localization.GetString("LabelUpdatedNever");
            }

            var age = DateTimeOffset.UtcNow - updated.Value;
            if (age.TotalMinutes < 1)
            {
                return localization.GetString("LabelUpdatedJustNow");
            }
            if (age.TotalHours < 1)
            {
                return localization.GetString("LabelUpdatedMinutes", Math.Max(1, (int)age.TotalMinutes));
            }
            if (age.TotalDays < 1)
            {
                return localization.GetString("LabelUpdatedHours", Math.Max(1, (int)age.TotalHours));
            }
            return localization.GetString("LabelUpdatedDays", Math.Max(1, (int)age.TotalDays));
        }
    }

    public void NotifyRelativeTimeChanged() => OnPropertyChanged(nameof(LastUpdatedText));

    public void RefreshBindings() => OnPropertyChanged(string.Empty);
}
