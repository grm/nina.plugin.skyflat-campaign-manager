using System.Collections.Concurrent;
using SkyFlatCampaignManager.Core.Utilities;

namespace SkyFlatCampaignManager.Core.Campaigns;

public sealed class CampaignService : ICampaignService
{
    // NINA confirms saved files on its own background task while the session runner reads and
    // updates the same campaign. Every read-modify-write runs under a process-wide lock per key.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);

    private readonly ICampaignRepository _repository;
    private readonly IClock _clock;

    public CampaignService(ICampaignRepository repository, IClock clock)
    {
        _repository = repository;
        _clock = clock;
    }

    public Task<CampaignState> GetOrCreateAsync(
        string campaignKey,
        string profileId,
        IEnumerable<FilterCampaignSettings> filters,
        CampaignOptions options,
        CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var existing = await _repository.LoadAsync(campaignKey, ct).ConfigureAwait(false);
            var requirement = Evaluate(existing, options);
            if (existing is not null && !requirement.IsRequired)
            {
                return existing;
            }

            if (existing is not null && requirement.IsIncomplete && !requirement.IsExpired && !requirement.IsInvalidated)
            {
                SyncFilterTargets(existing, filters);
                await _repository.SaveAsync(campaignKey, existing, ct).ConfigureAwait(false);
                return existing;
            }

            if (existing is not null && requirement.IsExpired && !options.AutoStartExpiredCampaign)
            {
                existing.Status = CampaignStatus.Expired;
                await _repository.SaveAsync(campaignKey, existing, ct).ConfigureAwait(false);
                return existing;
            }

            var created = CreateNew(campaignKey, profileId, filters, options);
            await _repository.SaveAsync(campaignKey, created, ct).ConfigureAwait(false);
            return created;
        }, ct);

    public async Task<CampaignRequirement> EvaluateRequirementAsync(string campaignKey, CampaignOptions options, CancellationToken ct = default)
    {
        var state = await _repository.LoadAsync(campaignKey, ct).ConfigureAwait(false);
        return Evaluate(state, options);
    }

    public Task<SavedFlatOutcome> RecordSavedFlatAsync(string campaignKey, SavedFlatRecord record, CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var state = await RequireAsync(campaignKey, ct).ConfigureAwait(false);
            if (state.SavedFlats.Any(r => string.Equals(r.Path, record.Path, StringComparison.OrdinalIgnoreCase)))
            {
                return new SavedFlatOutcome { Duplicate = true, Campaign = state };
            }

            // A confirmation that arrives after the campaign was invalidated/expired is recorded in the
            // ledger for traceability but never revives the old campaign's counters.
            var active = state.Status is CampaignStatus.InProgress or CampaignStatus.Completed;
            var counted = false;
            if (active && state.Filters.TryGetValue(record.FilterName, out var filter))
            {
                counted = filter.IsIncomplete;
                if (counted)
                {
                    filter.Accepted++;
                }

                filter.LastExposureSeconds = record.ExposureSeconds;
                filter.LastMeasuredAdu = record.MedianAdu;
                filter.LastMeasuredHistogramFraction = record.MedianFraction;
                if (record.SunAltitudeDegrees is { } altitude) filter.LastSunAltitudeDegrees = altitude;
                if (record.SqmMagnitudes is { } sqm) filter.LastSqmMagnitudes = sqm;
            }

            record.CountedTowardTarget = counted;
            state.SavedFlats.Add(record);
            if (active)
            {
                MaybeComplete(state);
            }

            await _repository.SaveAsync(campaignKey, state, ct).ConfigureAwait(false);
            return new SavedFlatOutcome { Counted = counted, Campaign = state };
        }, ct);

    public Task RejectFlatAsync(string campaignKey, string filterName, string reason, CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var state = await RequireAsync(campaignKey, ct).ConfigureAwait(false);
            if (state.Filters.TryGetValue(filterName, out var filter))
            {
                filter.Rejected++;
                filter.LastRejectionReason = reason;
                await _repository.SaveAsync(campaignKey, state, ct).ConfigureAwait(false);
            }

            return true;
        }, ct);

    public Task<CampaignState> MarkCompletedAsync(string campaignKey, CampaignOptions options, CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var state = await RequireAsync(campaignKey, ct).ConfigureAwait(false);
            state.Status = CampaignStatus.Completed;
            state.CompletedAtUtc ??= _clock.UtcNow;
            state.ValidUntilUtc = _clock.UtcNow.AddDays(Math.Max(1, options.ValidityDays));
            await _repository.SaveAsync(campaignKey, state, ct).ConfigureAwait(false);
            return state;
        }, ct);

    public Task<CampaignState> InvalidateAsync(string campaignKey, string reason, CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var state = await _repository.LoadAsync(campaignKey, ct).ConfigureAwait(false)
                        ?? new CampaignState { CampaignId = campaignKey, CampaignKey = campaignKey, CreatedAtUtc = _clock.UtcNow };
            state.Status = CampaignStatus.Invalidated;
            state.InvalidatedAtUtc = _clock.UtcNow;
            state.InvalidationReason = reason;
            state.ValidUntilUtc = null;
            await _repository.SaveAsync(campaignKey, state, ct).ConfigureAwait(false);
            return state;
        }, ct);

    public Task<CampaignState> ResetFilterAsync(string campaignKey, string filterName, CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var state = await RequireAsync(campaignKey, ct).ConfigureAwait(false);
            if (state.Filters.TryGetValue(filterName, out var filter))
            {
                filter.Accepted = 0;
                filter.Rejected = 0;
                filter.LastRejectionReason = null;
                // Ledger entries of a reset filter no longer back any count.
                state.SavedFlats.RemoveAll(r => string.Equals(r.FilterName, filterName, StringComparison.OrdinalIgnoreCase));
                state.Status = CampaignStatus.InProgress;
                state.CompletedAtUtc = null;
                state.ValidUntilUtc = null;
                await _repository.SaveAsync(campaignKey, state, ct).ConfigureAwait(false);
            }

            return state;
        }, ct);

    public Task<CampaignState> ResetAllAsync(
        string campaignKey,
        IEnumerable<FilterCampaignSettings> filters,
        string profileId,
        CampaignOptions options,
        CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var created = CreateNew(campaignKey, profileId, filters, options);
            await _repository.SaveAsync(campaignKey, created, ct).ConfigureAwait(false);
            return created;
        }, ct);

    public Task ExtendValidityAsync(string campaignKey, DateTime validUntilUtc, CancellationToken ct = default)
        => WithLockAsync(campaignKey, async () =>
        {
            var state = await RequireAsync(campaignKey, ct).ConfigureAwait(false);
            state.ValidUntilUtc = DateTime.SpecifyKind(validUntilUtc, DateTimeKind.Utc);
            if (state.Status == CampaignStatus.Expired)
            {
                state.Status = CampaignStatus.Completed;
            }

            await _repository.SaveAsync(campaignKey, state, ct).ConfigureAwait(false);
            return true;
        }, ct);

    private static async Task<T> WithLockAsync<T>(string campaignKey, Func<Task<T>> action, CancellationToken ct)
    {
        var gate = Locks.GetOrAdd(campaignKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private CampaignRequirement Evaluate(CampaignState? state, CampaignOptions options)
    {
        if (state is null || state.Status == CampaignStatus.None)
        {
            return new CampaignRequirement { IsRequired = true, NoCampaign = true, Reason = "No campaign exists." };
        }

        if (state.Status == CampaignStatus.Invalidated)
        {
            return new CampaignRequirement
            {
                IsRequired = true,
                IsInvalidated = true,
                Reason = state.InvalidationReason ?? "Campaign invalidated.",
                Campaign = state
            };
        }

        var expired = state.Status == CampaignStatus.Expired
                      || (state.ValidUntilUtc is { } until && until <= _clock.UtcNow)
                      || (state.Status == CampaignStatus.Completed
                          && state.CompletedAtUtc is { } completed
                          && completed.AddDays(Math.Max(1, options.ValidityDays)) <= _clock.UtcNow);

        if (expired)
        {
            return new CampaignRequirement
            {
                IsRequired = true,
                IsExpired = true,
                IsCompleted = state.Status == CampaignStatus.Completed || state.IsComplete,
                Reason = "Campaign expired.",
                Campaign = state
            };
        }

        if (state.Status == CampaignStatus.Completed && state.IsComplete)
        {
            return new CampaignRequirement
            {
                IsRequired = false,
                IsCompleted = true,
                Reason = "Campaign completed and still valid.",
                Campaign = state
            };
        }

        if (state.IsIncomplete || state.Status == CampaignStatus.InProgress)
        {
            return new CampaignRequirement
            {
                IsRequired = true,
                IsIncomplete = true,
                Reason = "Campaign incomplete.",
                Campaign = state
            };
        }

        return new CampaignRequirement
        {
            IsRequired = false,
            IsCompleted = true,
            Reason = "Campaign not required.",
            Campaign = state
        };
    }

    private CampaignState CreateNew(string campaignKey, string profileId, IEnumerable<FilterCampaignSettings> filters, CampaignOptions options)
    {
        var state = new CampaignState
        {
            SchemaVersion = PluginIdentity.CurrentSchemaVersion,
            CampaignKey = campaignKey,
            CampaignId = $"{_clock.UtcNow:yyyy-MM-dd}-{campaignKey}",
            ProfileId = profileId,
            CampaignName = options.CampaignName,
            CreatedAtUtc = _clock.UtcNow,
            Status = CampaignStatus.InProgress
        };

        foreach (var filter in filters.Where(f => f.Enabled && f.TargetCount > 0))
        {
            state.Filters[filter.FilterName] = new FilterProgress
            {
                FilterName = filter.FilterName,
                Target = filter.TargetCount,
                MinimumAcceptableCount = filter.MinimumAcceptableCount
            };
        }

        return state;
    }

    private static void SyncFilterTargets(CampaignState state, IEnumerable<FilterCampaignSettings> filters)
    {
        foreach (var filter in filters.Where(f => f.Enabled && f.TargetCount > 0))
        {
            if (!state.Filters.TryGetValue(filter.FilterName, out var progress))
            {
                state.Filters[filter.FilterName] = new FilterProgress
                {
                    FilterName = filter.FilterName,
                    Target = filter.TargetCount,
                    MinimumAcceptableCount = filter.MinimumAcceptableCount
                };
            }
            else
            {
                progress.Target = filter.TargetCount;
                progress.MinimumAcceptableCount = filter.MinimumAcceptableCount;
            }
        }
    }

    private void MaybeComplete(CampaignState state)
    {
        if (state.Filters.Count > 0 && state.Filters.Values.Where(f => f.Target > 0).All(f => f.IsComplete))
        {
            state.Status = CampaignStatus.Completed;
            state.CompletedAtUtc ??= _clock.UtcNow;
        }
        else
        {
            state.Status = CampaignStatus.InProgress;
            state.CompletedAtUtc = null;
        }
    }

    private async Task<CampaignState> RequireAsync(string campaignKey, CancellationToken ct)
    {
        return await _repository.LoadAsync(campaignKey, ct).ConfigureAwait(false)
               ?? throw new InvalidOperationException($"Campaign '{campaignKey}' not found.");
    }
}
