namespace SkyFlatCampaignManager.Core.Campaigns;

public interface ICampaignService
{
    Task<CampaignState> GetOrCreateAsync(string campaignKey, string profileId, IEnumerable<FilterCampaignSettings> filters, CampaignOptions options, CancellationToken ct = default);
    Task<CampaignRequirement> EvaluateRequirementAsync(string campaignKey, CampaignOptions options, CancellationToken ct = default);

    /// <summary>
    /// Records a file NINA confirmed it wrote, after SFCM validated the frame. In one atomic save:
    /// adds the ledger entry, advances the filter's accepted count (unless the filter is already
    /// complete), and updates the last exposure / level / sun altitude. Idempotent per file path:
    /// a second confirmation for the same path changes nothing.
    /// </summary>
    Task<SavedFlatOutcome> RecordSavedFlatAsync(string campaignKey, SavedFlatRecord record, CancellationToken ct = default);

    /// <summary>Counts a frame SFCM refused to let NINA save. The accepted count is never touched.</summary>
    Task RejectFlatAsync(string campaignKey, string filterName, string reason, CancellationToken ct = default);

    Task<CampaignState> MarkCompletedAsync(string campaignKey, CampaignOptions options, CancellationToken ct = default);
    Task<CampaignState> InvalidateAsync(string campaignKey, string reason, CancellationToken ct = default);
    Task<CampaignState> ResetFilterAsync(string campaignKey, string filterName, CancellationToken ct = default);
    Task<CampaignState> ResetAllAsync(string campaignKey, IEnumerable<FilterCampaignSettings> filters, string profileId, CampaignOptions options, CancellationToken ct = default);
    Task ExtendValidityAsync(string campaignKey, DateTime validUntilUtc, CancellationToken ct = default);
}

public sealed class CampaignRequirement
{
    public bool IsRequired { get; init; }
    public bool IsIncomplete { get; init; }
    public bool IsExpired { get; init; }
    public bool IsCompleted { get; init; }
    public bool IsInvalidated { get; init; }
    public bool NoCampaign { get; init; }
    public string Reason { get; init; } = string.Empty;
    public CampaignState? Campaign { get; init; }
}

public sealed class SavedFlatOutcome
{
    /// <summary>The file advanced the accepted count.</summary>
    public bool Counted { get; init; }

    /// <summary>The path was already in the ledger; nothing changed.</summary>
    public bool Duplicate { get; init; }

    public CampaignState? Campaign { get; init; }
}
