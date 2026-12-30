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

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private bool _canMoveUp;

    [ObservableProperty]
    private bool _canMoveDown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(AliasDisplay),
        nameof(Initials),
        nameof(HasOpGgProfile),
        nameof(LeagueOpGgUrl),
        nameof(ValorantOpGgUrl),
        nameof(OpGgUrl),
        nameof(RiotIdDisplay),
        nameof(RiotIdTooltip),
        nameof(NoteDisplay),
        nameof(HasVisibleNote),
        nameof(QuickSwitchDetail))]
    private bool _isStreamerMode;

    public string StatusLabel => Status switch
    {
        AccountStatus.Live => localization.GetString("BadgeLive"),
        AccountStatus.LastUsed => localization.GetString("BadgeLastUsed"),
        _ => string.Empty
    };

    public bool IsLiveConnected => Status == AccountStatus.Live;
    public bool IsLastUsed => Status == AccountStatus.LastUsed;

    public Guid Id => Record.Id;
    public string Alias => Record.Alias;
    public string AliasDisplay => GetAliasDisplay(IsStreamerMode);
    internal string GetAliasDisplay(bool streamerMode) => StreamerMode.GetAliasDisplay(Record, streamerMode, localization);

    public string RiotId => Record.RiotId;
    public bool HasRiotId => !string.IsNullOrWhiteSpace(Record.RiotId);
    public string RiotIdDisplay => IsStreamerMode && HasRiotId
        ? "••••#•••"
        : (HasRiotId ? Record.RiotId : localization.GetString("LabelNoRiotId"));
    public string RiotIdTooltip => IsStreamerMode && HasRiotId ? "••••#•••" : RiotIdDisplay;

    public bool HasLeague => Record.HasGame(RiotGame.LeagueOfLegends);
    public bool HasValorant => Record.HasGame(RiotGame.Valorant);
    public bool IsMultiGame => Record.IsMultiGame;
    public RiotGame DefaultGame => Record.Game;
    public RiotGame? SecondaryGame => Record.SecondaryGame;
    public bool IsLeague => HasLeague;

    public bool CanRefreshRank => (HasLeague || HasValorant) && LoLRegionMetadata.TrySplitRiotId(RiotId, out _, out _);

    public string GameDisplayName => IsMultiGame
        ? "League of Legends · VALORANT"
        : (HasLeague ? "League of Legends" : "VALORANT");

    public string GameBadgeText => IsMultiGame
        ? $"LoL · {RegionCode} + VALO"
        : (HasLeague ? $"LoL · {RegionCode}" : "VALORANT");

    public string PrimaryLaunchLabel => IsMultiGame
        ? (DefaultGame == RiotGame.LeagueOfLegends ? "LoL" : "VALO")
        : localization.GetString("BtnConnect");

    public string SecondaryLaunchLabel => SecondaryGame == RiotGame.LeagueOfLegends ? "LoL" : "VALO";

    public string PrimaryQuickLaunchLabel => IsMultiGame
        ? (DefaultGame == RiotGame.LeagueOfLegends ? "LoL" : "VALO")
        : string.Empty;

    public string RegionCode => HasLeague ? LoLRegionMetadata.Get(Record.Region).Code : string.Empty;
    public string Note => Record.Note;
    public string NoteDisplay => IsStreamerMode ? string.Empty : Record.Note;
    public bool HasVisibleNote => !string.IsNullOrWhiteSpace(NoteDisplay);

    public bool IsFavorite => Record.IsFavorite;
    public bool IsLeagueMain => HasLeague && Record.IsLeagueMain;
    public IReadOnlyList<string> Tags => Record.Tags;
    public bool HasTags => Record.Tags.Count > 0;

    public bool HasOpGgProfile => !IsStreamerMode && CanRefreshRank;
    public string LeagueOpGgUrl => !IsStreamerMode && HasLeague ? LoLRegionMetadata.GetOpGgUrl(Record.Region, Record.RiotId) : string.Empty;
    public string ValorantOpGgUrl => !IsStreamerMode && HasValorant ? ValorantOpGg.GetProfileUrl(Record.RiotId) : string.Empty;
    public string OpGgUrl => DefaultGame == RiotGame.Valorant && HasValorant
        ? ValorantOpGgUrl
        : (HasLeague ? LeagueOpGgUrl : ValorantOpGgUrl);

    public bool MatchesGameFilter(string gameFilter) => gameFilter switch
    {
        "lol" => HasLeague,
        "valorant" => HasValorant,
        _ => true
    };

    public bool Matches(string query) =>
        query.Length == 0 ||
        Alias.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        RiotId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Note.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        GameDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        GameBadgeText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Record.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
        (HasLeague && ("lol".Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       "league".Contains(query, StringComparison.OrdinalIgnoreCase))) ||
        (HasValorant && ("valo".Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         "valorant".Contains(query, StringComparison.OrdinalIgnoreCase)));

    public string Initials
    {
        get
        {
            var src = !IsStreamerMode && string.IsNullOrWhiteSpace(Alias) ? Record.Username : AliasDisplay;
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

    private RankSnapshot? LeagueRank => HasLeague ? Record.RankSnapshot : null;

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

    public bool HasSoloLpDelta => HasLeague && Record.RankSnapshot?.SoloLpDelta is int d && d != 0;
    public bool IsSoloLpDeltaPositive => (Record.RankSnapshot?.SoloLpDelta ?? 0) > 0;
    public string SoloLpDeltaText => Record.RankSnapshot?.SoloLpDelta is int d && d != 0
        ? (d > 0 ? $"+{d} LP" : $"{d} LP")
        : string.Empty;

    public ValorantRank? ValorantRank => HasValorant ? Record.RankSnapshot?.ValorantRank : null;
    public bool HasValorantRank => ValorantRank is not null;
    public string ValorantRankText => ValorantRank switch
    {
        null => string.Empty,
        { TierId: 0 } => localization.GetString("LabelUnranked"),
        { Rating: int rating } rank => $"{rank.TierName} · {rating} RR",
        var rank => rank.TierName
    };

    public bool HasValorantDelta => HasValorant && Record.RankSnapshot?.ValorantRatingDelta is int d && d != 0;
    public bool IsValorantDeltaPositive => (Record.RankSnapshot?.ValorantRatingDelta ?? 0) > 0;
    public string ValorantDeltaText => Record.RankSnapshot?.ValorantRatingDelta is int d && d != 0
        ? (d > 0 ? $"+{d} RR" : $"{d} RR")
        : string.Empty;

    public bool HasLeagueRankData => HasLeague && (SoloQueue is not null || HasFlexRank);
    public bool HasRankData => HasLeagueRankData || HasValorantRank;
    public bool HasPrimaryRank => DefaultGame == RiotGame.Valorant
        ? (HasValorantRank || HasSoloRank)
        : (HasSoloRank || HasValorantRank);

    public string PrimaryRankText => DefaultGame == RiotGame.Valorant
        ? (HasValorantRank ? ValorantRankText : SoloRankText)
        : (HasLeague ? (SoloQueue is not null ? SoloRankText : (HasValorantRank ? ValorantRankText : SoloRankText)) : ValorantRankText);

    public string QuickSwitchDetail
    {
        get
        {
            if (HasLeagueRankData && HasValorantRank)
            {
                return $"{SoloRankText} · {ValorantRankText}";
            }

            return HasRankData ? PrimaryRankText : RiotIdDisplay;
        }
    }

    public bool HasWinRate => SoloQueue is { TotalGames: > 0 };
    public string SoloWinLossOnlyText => SoloQueue is { TotalGames: > 0 }
        ? $"{SoloQueue.Wins}W / {SoloQueue.Losses}L"
        : string.Empty;
    public string SoloWinRateText => SoloQueue is { TotalGames: > 0 }
        ? $"{SoloQueue.WinRatePercent}%"
        : string.Empty;

    private (RankSource Source, DateTimeOffset? UpdatedUtc) DisplayedObservation
    {
        get
        {
            if (Record.RankSnapshot is not { } snapshot)
            {
                return (RankSource.None, null);
            }

            var showValorant = HasValorantRank && (DefaultGame == RiotGame.Valorant || !HasLeagueRankData);
            if (!showValorant)
            {
                return HasLeague ? (snapshot.Source, snapshot.LastUpdatedUtc) : (RankSource.None, null);
            }

            var legacy = !HasLeagueRankData && snapshot.ValorantSource == RankSource.None && snapshot.ValorantLastUpdatedUtc is null;
            return legacy
                ? (snapshot.Source, snapshot.LastUpdatedUtc)
                : (snapshot.ValorantSource, snapshot.ValorantLastUpdatedUtc);
        }
    }

    public RankSource RankSource => DisplayedObservation.Source;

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
            var updated = DisplayedObservation.UpdatedUtc;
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

    public int GetSortRankScore(string gameFilter) => gameFilter switch
    {
        "lol" => SoloQueue?.RankScore ?? 0,
        "valorant" => ValorantRank is { } vr ? vr.TierId * 100_000 + (vr.Rating ?? 0) : 0,
        _ => DefaultGame == RiotGame.Valorant
            ? (ValorantRank is { } vr2 ? vr2.TierId * 100_000 + (vr2.Rating ?? 0) : (SoloQueue?.RankScore ?? 0))
            : Math.Max(SoloQueue?.RankScore ?? 0, ValorantRank is { } vr3 ? vr3.TierId * 100_000 + (vr3.Rating ?? 0) : 0)
    };

    public void NotifyRelativeTimeChanged() => OnPropertyChanged(nameof(LastUpdatedText));

    public void RefreshBindings() => OnPropertyChanged(string.Empty);
}
