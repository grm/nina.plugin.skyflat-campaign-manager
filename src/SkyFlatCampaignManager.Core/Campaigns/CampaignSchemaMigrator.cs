namespace SkyFlatCampaignManager.Core.Campaigns;

/// <summary>
/// Upgrades persisted campaign state in memory. The upgraded document is written with the current
/// schema at the next save. Accepted/rejected counts are never modified by a migration.
/// </summary>
public static class CampaignSchemaMigrator
{
    public static CampaignState Migrate(CampaignState state, string campaignKey)
    {
        if (state.SchemaVersion <= 0)
        {
            state.SchemaVersion = 1;
        }

        if (state.SchemaVersion > PluginIdentity.CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Campaign schema {state.SchemaVersion} is newer than supported {PluginIdentity.CurrentSchemaVersion}.");
        }

        state.Filters = state.Filters is null
            ? new Dictionary<string, FilterProgress>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, FilterProgress>(state.Filters, StringComparer.OrdinalIgnoreCase);

        // v1 → v2: add the saved-flat ledger and the campaign key. Frames accepted under v1 keep
        // their count; they simply have no ledger entry (their files were written before v2).
        state.SavedFlats ??= new List<SavedFlatRecord>();
        if (string.IsNullOrWhiteSpace(state.CampaignKey))
        {
            state.CampaignKey = campaignKey;
        }

        state.SchemaVersion = PluginIdentity.CurrentSchemaVersion;
        return state;
    }
}
