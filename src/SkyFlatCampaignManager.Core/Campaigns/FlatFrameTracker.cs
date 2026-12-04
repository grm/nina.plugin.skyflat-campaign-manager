using SkyFlatCampaignManager.Core.Acquisition;
using SkyFlatCampaignManager.Core.Astronomy;
using SkyFlatCampaignManager.Core.Equipment;
using SkyFlatCampaignManager.Core.Utilities;

namespace SkyFlatCampaignManager.Core.Campaigns;

/// <summary>Progress notification for one frame NINA wanted to save.</summary>
public sealed class FlatFrameRecord
{
    public string FilterName { get; init; } = string.Empty;
    public bool Saved { get; init; }
    public bool Counted { get; init; }
    public string Reason { get; init; } = string.Empty;
    public double ExposureSeconds { get; init; }
    public double MedianAdu { get; init; }
    public double MedianFraction { get; init; }
    public CampaignState? Campaign { get; init; }
}

/// <summary>
/// Session-wide guard of the campaign counter.
///
/// 1. <see cref="FlatBatchGate.EvaluateAsync"/> runs before NINA writes a frame. Rejected frames are
///    never forwarded to NINA's save queue (so never written) and never counted.
/// 2. An accepted frame becomes <i>pending</i>. It is counted only when NINA reports, through
///    <see cref="ConfirmSavedAsync"/>, that the file was written. A save that fails never confirms.
/// 3. Confirmation is idempotent per path (ledger in <see cref="CampaignState.SavedFlats"/>).
/// </summary>
public sealed class FlatFrameTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<object, PendingFlat> _pending = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _consecutiveRejects = new(StringComparer.OrdinalIgnoreCase);
    private readonly ICampaignService _campaigns;
    private readonly string _campaignKey;
    private readonly CampaignOptions _options;
    private readonly ISunAltitudeProvider _sun;
    private readonly IClock _clock;
    private readonly Func<double?>? _sqmReader;
    private readonly Action<string>? _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private TaskCompletionSource<bool> _drained = Completed();

    public FlatFrameTracker(
        ICampaignService campaigns,
        string campaignKey,
        CampaignOptions options,
        ISunAltitudeProvider sun,
        IClock clock,
        Func<double?>? sqmReader = null,
        Action<string>? log = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _campaigns = campaigns;
        _campaignKey = campaignKey;
        _options = options;
        _sun = sun;
        _clock = clock;
        _sqmReader = sqmReader;
        _log = log;
        _delay = delay ?? Task.Delay;
    }

    public event Action<FlatFrameRecord>? FrameRecorded;

    public int PendingCount { get { lock (_sync) return _pending.Count; } }
    public int CountedThisSession { get; private set; }
    public int SavedThisSession { get; private set; }
    public int RejectedThisSession { get; private set; }

    public FlatBatchGate BeginBatch(FilterCampaignSettings filter, int remaining, CampaignMode mode, CancellationTokenSource batchCancellation)
        => new(this, filter, remaining, mode, batchCancellation);

    /// <summary>Called when NINA reports a written file. Unknown keys (frames SFCM did not gate) are ignored.</summary>
    public async Task ConfirmSavedAsync(object frameKey, string path)
    {
        PendingFlat? pending;
        lock (_sync)
        {
            if (!_pending.Remove(frameKey, out pending)) return;
        }

        try
        {
            var record = new SavedFlatRecord
            {
                Path = path,
                FilterName = pending.FilterName,
                Mode = pending.Mode,
                SavedAtUtc = _clock.UtcNow,
                ExposureSeconds = pending.Frame.ExposureSeconds,
                MedianAdu = pending.Frame.Statistics.MedianAdu,
                MedianFraction = pending.Frame.Statistics.MedianFraction,
                MeanAdu = pending.Frame.Statistics.MeanAdu,
                SaturatedFraction = pending.Frame.Statistics.SaturatedFraction,
                Gain = pending.Frame.Gain,
                Offset = pending.Frame.Offset,
                SunAltitudeDegrees = Safe(() => _sun.GetSunAltitudeDegrees(_clock.UtcNow)),
                SqmMagnitudes = Safe(() => _sqmReader?.Invoke())
            };

            var outcome = await _campaigns.RecordSavedFlatAsync(_campaignKey, record).ConfigureAwait(false);
            lock (_sync)
            {
                if (!outcome.Duplicate) SavedThisSession++;
                if (outcome.Counted) CountedThisSession++;
            }

            var reason = outcome.Duplicate ? "already recorded"
                : outcome.Counted ? "validated and saved"
                : "saved after the filter target was reached; not counted";
            _log?.Invoke($"{pending.FilterName}: {path} {reason}.");
            Raise(new FlatFrameRecord
            {
                FilterName = pending.FilterName,
                Saved = true,
                Counted = outcome.Counted,
                Reason = reason,
                ExposureSeconds = pending.Frame.ExposureSeconds,
                MedianAdu = pending.Frame.Statistics.MedianAdu,
                MedianFraction = pending.Frame.Statistics.MedianFraction,
                Campaign = outcome.Campaign
            });
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Could not record saved flat {path}: {ex.Message}. It is not counted.");
        }
        finally
        {
            lock (_sync)
            {
                if (_pending.Count == 0) _drained.TrySetResult(true);
            }
        }
    }

    /// <summary>Waits until every forwarded frame was confirmed, or the timeout elapsed. True when nothing is pending.</summary>
    public async Task<bool> WaitForPendingAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task drained;
        lock (_sync)
        {
            if (_pending.Count == 0) return true;
            drained = _drained.Task;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = _delay(timeout, timeoutCts.Token);
        await Task.WhenAny(drained, delay).ConfigureAwait(false);
        timeoutCts.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
        return PendingCount == 0;
    }

    internal async Task<FlatGateDecision> EvaluateAsync(FlatBatchGate batch, object frameKey, FlatFrameObservation frame)
    {
        var validation = FlatFrameValidator.Validate(frame.Statistics, new FlatValidationRequest
        {
            TargetHistogramFraction = batch.Filter.TargetHistogramFraction,
            TargetToleranceFraction = batch.Filter.TargetToleranceFraction,
            MaxSaturationFraction = _options.MaxSaturationFraction,
            ExpectedFilterName = batch.Filter.FilterName,
            ActualFilterName = frame.FilterName,
            ExpectedGain = batch.Filter.Gain,
            ActualGain = frame.Gain,
            ExpectedOffset = batch.Filter.Offset,
            ActualOffset = frame.Offset
        });

        if (!validation.IsAccepted)
        {
            return await RejectAsync(batch, frame, validation).ConfigureAwait(false);
        }

        lock (_sync)
        {
            if (batch.Forwarded >= batch.Requested)
            {
                // Not a quality rejection: this batch already forwarded every remaining flat.
                return new FlatGateDecision { Save = false, Reason = "Filter target already covered by this batch.", Validation = validation };
            }

            batch.Forwarded++;
            _consecutiveRejects[batch.Filter.FilterName] = 0;
            if (_pending.Count == 0 && _drained.Task.IsCompleted) _drained = Pending();
            _pending[frameKey] = new PendingFlat(batch.Filter.FilterName, batch.Mode, frame);
        }

        return new FlatGateDecision { Save = true, Reason = "Accepted", Validation = validation };
    }

    private async Task<FlatGateDecision> RejectAsync(FlatBatchGate batch, FlatFrameObservation frame, FlatValidationResult validation)
    {
        bool stop;
        lock (_sync)
        {
            batch.Rejected++;
            RejectedThisSession++;
            var streak = _consecutiveRejects.TryGetValue(batch.Filter.FilterName, out var s) ? s + 1 : 1;
            _consecutiveRejects[batch.Filter.FilterName] = streak;
            stop = streak >= Math.Max(1, _options.MaxRejectedAttemptsPerFilter);
            if (stop) batch.StoppedForRejections = true;
        }

        _log?.Invoke($"{batch.Filter.FilterName}: frame rejected before save — {validation.Reason}");
        try
        {
            await _campaigns.RejectFlatAsync(_campaignKey, batch.Filter.FilterName, validation.Reason).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Could not persist rejection for {batch.Filter.FilterName}: {ex.Message}");
        }

        Raise(new FlatFrameRecord
        {
            FilterName = batch.Filter.FilterName,
            Saved = false,
            Counted = false,
            Reason = validation.Reason,
            ExposureSeconds = frame.ExposureSeconds,
            MedianAdu = frame.Statistics.MedianAdu,
            MedianFraction = frame.Statistics.MedianFraction
        });

        if (stop)
        {
            _log?.Invoke($"{batch.Filter.FilterName}: {_options.MaxRejectedAttemptsPerFilter} consecutive rejections; stopping this filter for the session.");
            batch.Cancel();
        }

        return new FlatGateDecision { Save = false, Reason = validation.Reason, Validation = validation };
    }

    private void Raise(FlatFrameRecord record)
    {
        try { FrameRecorded?.Invoke(record); }
        catch (Exception ex) { _log?.Invoke($"Progress handler failed: {ex.Message}"); }
    }

    private static double? Safe(Func<double?> read)
    {
        try
        {
            var value = read();
            return value is { } v && double.IsFinite(v) ? v : null;
        }
        catch
        {
            return null;
        }
    }

    private static TaskCompletionSource<bool> Completed()
    {
        var tcs = Pending();
        tcs.SetResult(true);
        return tcs;
    }

    private static TaskCompletionSource<bool> Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed record PendingFlat(string FilterName, CampaignMode Mode, FlatFrameObservation Frame);
}

/// <summary>Save gate for one native Twilight Sky Flats batch (one filter).</summary>
public sealed class FlatBatchGate : IFlatSaveGate
{
    private readonly FlatFrameTracker _tracker;
    private readonly CancellationTokenSource _batchCancellation;

    internal FlatBatchGate(FlatFrameTracker tracker, FilterCampaignSettings filter, int requested, CampaignMode mode, CancellationTokenSource batchCancellation)
    {
        _tracker = tracker;
        Filter = filter;
        Requested = requested;
        Mode = mode;
        _batchCancellation = batchCancellation;
    }

    public FilterCampaignSettings Filter { get; }
    public CampaignMode Mode { get; }

    /// <summary>Validated flats still needed for this filter when the batch started.</summary>
    public int Requested { get; }

    /// <summary>Frames forwarded to NINA's save queue.</summary>
    public int Forwarded { get; internal set; }

    /// <summary>Frames NINA wanted to save that SFCM refused.</summary>
    public int Rejected { get; internal set; }

    public bool StoppedForRejections { get; internal set; }

    public Task<FlatGateDecision> EvaluateAsync(object frameKey, FlatFrameObservation frame)
        => _tracker.EvaluateAsync(this, frameKey, frame);

    internal void Cancel()
    {
        try { _batchCancellation.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
