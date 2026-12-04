using SkyFlatCampaignManager.Core.Campaigns;

namespace SkyFlatCampaignManager.Core.Filters;

/// <summary>User-facing explanation of each filter-order strategy, shown under the selector.</summary>
public static class FilterOrderStrategyDescriptions
{
    public static string Describe(FilterOrderStrategyKind kind) => kind switch
    {
        FilterOrderStrategyKind.Manual =>
            "Strict: Eve# at dusk, Morn# at dawn, lowest number first; resumes in the same order. If the sky is not ready yet for the next filter, SFCM waits for it instead of jumping ahead. A filter is skipped only when it is complete, when twilight has passed its exposure range for this session, or after repeated rejections/errors. Never replaced by Adaptive.",
        FilterOrderStrategyKind.UserPriority =>
            "Strict: Prio column, lowest number first, same rules as Manual. Eve#/Morn# are ignored.",
        FilterOrderStrategyKind.Adaptive =>
            "Flexible: first the filter whose last validated exposure is closest to the limit twilight is pushing it toward (evening: max, morning: min). Filters without history follow, in manual order. If the sky is not ready for one filter, the next ready one is used.",
        FilterOrderStrategyKind.RecommendedMorningEvening =>
            "Flexible: evening = longest last validated exposure first, morning = shortest first. Filters without history follow, in manual order.",
        FilterOrderStrategyKind.HighestExposureFirst =>
            "Flexible: longest last validated exposure first, evening and morning.",
        FilterOrderStrategyKind.LowestExposureFirst =>
            "Flexible: shortest last validated exposure first, evening and morning.",
        FilterOrderStrategyKind.ClosestToOptimalWindow =>
            "Flexible: the filter whose last validated flat was taken at the sun altitude nearest to now.",
        _ => Describe(FilterOrderStrategyKind.Adaptive)
    };
}
