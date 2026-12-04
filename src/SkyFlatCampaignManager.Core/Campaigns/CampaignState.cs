using System.Text.Json.Serialization;

namespace SkyFlatCampaignManager.Core.Campaigns;

public sealed class CampaignState
{
    public int SchemaVersion { get; set; } = PluginIdentity.CurrentSchemaVersion;

    /// <summary>Sequencer campaign key this file belongs to (added in schema 2).</summary>
    public string CampaignKey { get; set; } = string.Empty;

    public string CampaignId { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public string CampaignName { get; set; } = PluginIdentity.DisplayName;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? ValidUntilUtc { get; set; }
    public DateTime? InvalidatedAtUtc { get; set; }
    public string? InvalidationReason { get; set; }
    public CampaignStatus Status { get; set; } = CampaignStatus.None;
    public string? OpticalTrainFingerprint { get; set; }
    public Dictionary<string, FilterProgress> Filters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Ledger of every file NINA confirmed it wrote for this campaign (schema 2+). Each entry passed
    /// SFCM validation before NINA was allowed to save it. <see cref="SavedFlatRecord.CountedTowardTarget"/>
    /// tells which ones advanced <see cref="FilterProgress.Accepted"/>. Campaigns migrated from schema 1
    /// keep their counts without ledger entries for frames taken before the migration.
    /// </summary>
    public List<SavedFlatRecord> SavedFlats { get; set; } = new();

    [JsonIgnore]
    public bool IsIncomplete =>
        Status == CampaignStatus.InProgress && Filters.Values.Any(f => f.IsIncomplete);

    [JsonIgnore]
    public bool IsComplete =>
        Status == CampaignStatus.Completed ||
        (Filters.Count > 0 && Filters.Values.Where(f => f.Target > 0).All(f => f.IsComplete));

    public int TotalAccepted => Filters.Values.Sum(f => f.Accepted);
    public int TotalTarget => Filters.Values.Sum(f => f.Target);
    public int TotalRemaining => Filters.Values.Sum(f => f.Remaining);

    /// <summary>
    /// Campaign-wide completion distinction across all filters with a target. <c>Complete</c>
    /// requires every filter to reach its target — reaching only the minimum everywhere is
    /// <see cref="FilterCompletionStatus.MinimumReached"/> and never marks the campaign done.
    /// </summary>
    [JsonIgnore]
    public FilterCompletionStatus CompletionStatus
    {
        get
        {
            var active = Filters.Values.Where(f => f.Target > 0).ToList();
            if (active.Count == 0) return FilterCompletionStatus.Incomplete;
            if (active.All(f => f.Status == FilterCompletionStatus.Complete)) return FilterCompletionStatus.Complete;
            return active.All(f => f.Status != FilterCompletionStatus.Incomplete)
                ? FilterCompletionStatus.MinimumReached
                : FilterCompletionStatus.Incomplete;
        }
    }
}

/// <summary>One file written by NINA for this campaign, after SFCM validated it.</summary>
public sealed class SavedFlatRecord
{
    /// <summary>Full path reported by NINA's <c>ImageSaved</c> event. Unique key of the ledger.</summary>
    public string Path { get; set; } = string.Empty;

    public string FilterName { get; set; } = string.Empty;
    public CampaignMode Mode { get; set; }
    public DateTime SavedAtUtc { get; set; }
    public double ExposureSeconds { get; set; }
    public double MedianAdu { get; set; }
    public double MedianFraction { get; set; }
    public double MeanAdu { get; set; }
    public double SaturatedFraction { get; set; }
    public int Gain { get; set; } = -1;
    public int Offset { get; set; } = -1;
    public double? SunAltitudeDegrees { get; set; }
    public double? SqmMagnitudes { get; set; }

    /// <summary>
    /// True when this file advanced the filter's accepted count. False only for a validated file that
    /// arrived after the filter had already reached its target (surplus) — it is kept but not counted.
    /// </summary>
    public bool CountedTowardTarget { get; set; }
}
