namespace SkyFlatCampaignManager.Core.Campaigns;

/// <summary>
/// Distinguishes "enough to be usable" from "fully done" for a single filter or the whole
/// campaign. Only <see cref="Complete"/> counts toward marking a multi-day campaign
/// <see cref="CampaignStatus.Completed"/> — <see cref="MinimumReached"/> is informational.
/// </summary>
public enum FilterCompletionStatus
{
    Incomplete,
    MinimumReached,
    Complete
}

public sealed class FilterProgress
{
    public string FilterName { get; set; } = string.Empty;
    public int Target { get; set; }

    /// <summary>Copied from <see cref="FilterCampaignSettings.MinimumAcceptableCount"/>. 0 disables the distinction.</summary>
    public int MinimumAcceptableCount { get; set; }

    /// <summary>
    /// Validated flats: files NINA confirmed written after passing SFCM validation. Never advanced by
    /// search probes, rejected frames, queued-but-unwritten saves, or surplus frames.
    /// </summary>
    public int Accepted { get; set; }

    /// <summary>Frames NINA wanted to save that SFCM rejected (median, saturation, filter/gain/offset). Never saved.</summary>
    public int Rejected { get; set; }

    public string? LastRejectionReason { get; set; }
    public double? LastExposureSeconds { get; set; }
    public double? LastMeasuredAdu { get; set; }

    /// <summary>Last validated median as a fraction of full scale (0.0–1.0).</summary>
    public double? LastMeasuredHistogramFraction { get; set; }

    /// <summary>Sun altitude at the last validated flat. Used by the ClosestToOptimalWindow order.</summary>
    public double? LastSunAltitudeDegrees { get; set; }

    public double? LastSqmMagnitudes { get; set; }

    public int Remaining => Math.Max(0, Target - Accepted);
    public bool IsComplete => Accepted >= Target && Target > 0;
    public bool IsIncomplete => Target > 0 && Accepted < Target;
    public bool HasReachedMinimum => MinimumAcceptableCount > 0 && Accepted >= MinimumAcceptableCount;

    public FilterCompletionStatus Status =>
        IsComplete ? FilterCompletionStatus.Complete
        : HasReachedMinimum ? FilterCompletionStatus.MinimumReached
        : FilterCompletionStatus.Incomplete;
}
