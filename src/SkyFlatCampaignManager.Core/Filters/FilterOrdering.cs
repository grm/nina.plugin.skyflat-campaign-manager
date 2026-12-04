using SkyFlatCampaignManager.Core.Campaigns;

namespace SkyFlatCampaignManager.Core.Filters;

/// <summary>
/// Orders runnable filters for a session. Pure function of the configuration and persisted
/// campaign state, so the same order is obtained after a pause, a NINA restart or the next twilight.
///
/// "Learned" inputs come from the last validated flat of each filter (persisted
/// <see cref="FilterProgress.LastExposureSeconds"/> / <see cref="FilterProgress.LastSunAltitudeDegrees"/>).
/// Filters with no history are placed after the known ones, in manual order.
/// </summary>
public static class FilterOrdering
{
    /// <summary>
    /// Strict strategies follow their configured order literally: the runner waits for the head
    /// filter rather than jumping ahead when the sky is not ready for it yet.
    /// </summary>
    public static bool IsStrict(FilterOrderStrategyKind kind)
        => kind is FilterOrderStrategyKind.Manual or FilterOrderStrategyKind.UserPriority;

    public static IReadOnlyList<FilterCampaignSettings> Order(
        FilterOrderStrategyKind kind,
        IReadOnlyList<FilterCampaignSettings> candidates,
        CampaignState campaign,
        CampaignMode mode,
        double? sunAltitudeDegrees)
    {
        // OrderBy is stable: equal keys keep the filter-wheel order of `candidates`.
        var manual = candidates.OrderBy(f => ManualOrder(f, mode)).ToList();

        double? LastExposure(FilterCampaignSettings f)
            => campaign.Filters.TryGetValue(f.FilterName, out var p) && p.LastExposureSeconds is > 0 ? p.LastExposureSeconds : null;

        IReadOnlyList<FilterCampaignSettings> KnownFirst(Func<FilterCampaignSettings, double?> key, bool descending)
        {
            var known = manual.Where(f => key(f) is not null);
            var ordered = descending ? known.OrderByDescending(f => key(f)!.Value) : known.OrderBy(f => key(f)!.Value);
            return ordered.Concat(manual.Where(f => key(f) is null)).ToList();
        }

        return kind switch
        {
            FilterOrderStrategyKind.Manual => manual,
            FilterOrderStrategyKind.UserPriority => candidates.OrderBy(f => f.Priority).ToList(),
            FilterOrderStrategyKind.HighestExposureFirst => KnownFirst(LastExposure, descending: true),
            FilterOrderStrategyKind.LowestExposureFirst => KnownFirst(LastExposure, descending: false),
            FilterOrderStrategyKind.RecommendedMorningEvening => KnownFirst(LastExposure, descending: mode != CampaignMode.Morning),
            FilterOrderStrategyKind.ClosestToOptimalWindow => KnownFirst(f =>
                sunAltitudeDegrees is { } now
                && campaign.Filters.TryGetValue(f.FilterName, out var p)
                && p.LastSunAltitudeDegrees is { } last
                    ? Math.Abs(last - now)
                    : null, descending: false),
            _ => KnownFirst(f => Urgency(f, LastExposure(f), mode), descending: false)
        };
    }

    public static int ManualOrder(FilterCampaignSettings filter, CampaignMode mode)
        => mode == CampaignMode.Morning ? filter.ManualMorningOrder : filter.ManualEveningOrder;

    /// <summary>
    /// Adaptive urgency: how close the last known exposure is to the bound twilight is pushing it
    /// toward (evening: maximum, morning: minimum). Smaller = will become unusable sooner.
    /// </summary>
    private static double? Urgency(FilterCampaignSettings f, double? exposure, CampaignMode mode)
    {
        if (exposure is not { } e) return null;
        return mode == CampaignMode.Morning
            ? e / Math.Max(f.MinExposureSeconds, 1e-6)
            : Math.Max(f.MaxExposureSeconds, 1e-6) / e;
    }
}
