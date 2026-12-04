namespace SkyFlatCampaignManager.Core.Campaigns;

/// <summary>One row of the per-filter progress table shown in the sequencer and on the options page.</summary>
public sealed class FilterProgressRow
{
    public string FilterName { get; init; } = string.Empty;
    public bool Enabled { get; init; }

    /// <summary>Validated flats (saved by NINA after passing SFCM validation).</summary>
    public int Validated { get; init; }

    public int Target { get; init; }
    public int Minimum { get; init; }
    public int Remaining { get; init; }

    /// <summary>Frames refused before save in this campaign.</summary>
    public int Rejected { get; init; }

    public string Status { get; init; } = string.Empty;
}

public static class CampaignProgressReport
{
    /// <summary>
    /// Builds the table for the campaign the next run would continue. A missing, expired or
    /// invalidated campaign is shown as a fresh one (0 validated), because that is what the next run
    /// starts; filters added to the configuration since the campaign started appear with 0 validated.
    /// </summary>
    public static IReadOnlyList<FilterProgressRow> Build(CampaignRequirement requirement, IEnumerable<FilterCampaignSettings> filters)
    {
        var fresh = requirement.NoCampaign || requirement.IsExpired || requirement.IsInvalidated;
        var campaign = fresh ? null : requirement.Campaign;
        var freshLabel = requirement.IsInvalidated ? "Invalidated — restarts"
            : requirement.IsExpired ? "Expired — restarts"
            : "Not started";
        var rows = new List<FilterProgressRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in filters)
        {
            seen.Add(f.FilterName);
            FilterProgress? p = null;
            campaign?.Filters.TryGetValue(f.FilterName, out p);
            var enabled = f.Enabled && f.TargetCount > 0;
            var validated = p?.Accepted ?? 0;
            var target = enabled ? f.TargetCount : p?.Target ?? 0;
            var minimum = enabled ? f.MinimumAcceptableCount : p?.MinimumAcceptableCount ?? 0;
            rows.Add(Row(f.FilterName, enabled, validated, target, minimum, p?.Rejected ?? 0,
                fresh && enabled ? freshLabel : null));
        }

        if (campaign is not null)
        {
            foreach (var p in campaign.Filters.Values.Where(p => !seen.Contains(p.FilterName)))
            {
                rows.Add(Row(p.FilterName, false, p.Accepted, p.Target, p.MinimumAcceptableCount, p.Rejected, "Not in filter wheel"));
            }
        }

        return rows;
    }

    private static FilterProgressRow Row(string name, bool enabled, int validated, int target, int minimum, int rejected, string? statusOverride)
    {
        var remaining = Math.Max(0, target - validated);
        var status = statusOverride
            ?? (!enabled ? "Disabled"
            : target > 0 && validated >= target ? "Complete"
            : minimum > 0 && validated >= minimum ? "Minimum reached"
            : "Incomplete");
        return new FilterProgressRow
        {
            FilterName = name,
            Enabled = enabled,
            Validated = validated,
            Target = target,
            Minimum = minimum,
            Remaining = enabled ? remaining : 0,
            Rejected = rejected,
            Status = status
        };
    }
}
