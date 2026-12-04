using SkyFlatCampaignManager.Core.Acquisition;
using SkyFlatCampaignManager.Core.Astronomy;
using SkyFlatCampaignManager.Core.Equipment;
using SkyFlatCampaignManager.Core.Errors;
using SkyFlatCampaignManager.Core.Filters;
using SkyFlatCampaignManager.Core.Notifications;
using SkyFlatCampaignManager.Core.Utilities;

namespace SkyFlatCampaignManager.Core.Campaigns;

public sealed class SkyFlatSessionRequest
{
    public string CampaignKey { get; init; } = "default";
    public string ProfileId { get; init; } = "profile";
    public CampaignMode Mode { get; init; } = CampaignMode.Automatic;
    public FilterOrderStrategyKind Strategy { get; init; } = FilterOrderStrategyKind.Manual;
    public double MaxDurationMinutes { get; init; } = 90;
    public bool AllowWaitForSky { get; init; } = true;
    public double MaxWaitMinutes { get; init; } = 45;

    /// <summary>Scale the retry delay with how far the sky was from usable (else always the minimum).</summary>
    public bool AdaptiveProbeWait { get; init; } = true;

    /// <summary>Minimum delay before retrying a filter NINA reported as "not ready yet". Floored at <see cref="PluginIdentity.MinimumRetryWaitSeconds"/>.</summary>
    public double MinProbeWaitSeconds { get; init; } = 30;

    public double MaxProbeWaitSeconds { get; init; } = 120;
    public bool SkipLateEveningStart { get; init; } = true;
    public double LatestEveningStartSunAltitudeDegrees { get; init; } = -10;
    public WhenNoFilterFeasibleAction WhenNoFilterFeasible { get; init; } = WhenNoFilterFeasibleAction.Wait;
    public OnFilterErrorAction OnFilterError { get; init; } = OnFilterErrorAction.ContinueNextFilter;
    public bool DitherBetweenFrames { get; init; }

    /// <summary>
    /// Take up to two unsaved probe exposures before each NINA batch and skip NINA's exposure search
    /// when they prove the sky cannot serve the filter right now (<see cref="SkyPreCheck"/>).
    /// </summary>
    public bool PreCheckSky { get; init; } = true;

    public MountPointingRequest Pointing { get; init; } = new();
    public CampaignOptions Options { get; init; } = new();
    public IReadOnlyList<FilterCampaignSettings> Filters { get; init; } = Array.Empty<FilterCampaignSettings>();
    public ISkyFlatSessionEventSink? EventSink { get; init; }

    /// <summary>Optional SQM reading (mag/arcsec²) stored with each saved flat. Failures and nulls are ignored.</summary>
    public Func<double?>? SqmReader { get; init; }
}

public sealed class SkyFlatSessionProgress
{
    public SessionState State { get; set; } = SessionState.Idle;
    public string? CurrentFilter { get; set; }
    public int Accepted { get; set; }
    public int Remaining { get; set; }
    public double? MeasuredAdu { get; set; }
    public double? MeasuredHistogramFraction { get; set; }
    public double? ExposureSeconds { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
    public string? WaitReason { get; set; }
    public string? StopReason { get; set; }

    /// <summary>Last sun altitude sampled by the session.</summary>
    public double? SunAltitudeDegrees { get; set; }

    /// <summary>Validated flats / target of <see cref="CurrentFilter"/> (0/0 when unknown).</summary>
    public int FilterAccepted { get; set; }
    public int FilterTarget { get; set; }
}

public sealed class SkyFlatSessionResult
{
    public SessionState FinalState { get; init; }
    public string StopReason { get; init; } = string.Empty;
    public CampaignState? Campaign { get; init; }

    /// <summary>Flats that advanced the campaign during this session (NINA-confirmed saves that passed validation).</summary>
    public int AcceptedThisSession { get; init; }

    /// <summary>Frames NINA wanted to save that SFCM refused (never written).</summary>
    public int RejectedThisSession { get; init; }

    public bool IsPartialSuccess => FinalState is SessionState.StoppedByWindow or SessionState.StoppedByTimeout;
    public bool IsSuccess => FinalState is SessionState.Completed || IsPartialSuccess;
}

/// <summary>
/// Orchestrates a twilight session: campaign requirement, direction-aware window, filter order,
/// waits, lifecycle events and persistence. Each filter is acquired by one or more native NINA
/// Twilight Sky Flats batches (<see cref="ISkyFlatBatchExecutor"/>); every frame NINA wants to save
/// goes through <see cref="FlatFrameTracker"/> first.
/// </summary>
public sealed class SkyFlatSessionRunner
{
    private static readonly TimeSpan WindowPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BatchMonitorInterval = TimeSpan.FromSeconds(5);

    private readonly ICampaignService _campaigns;
    private readonly ISkyFlatBatchExecutor _executor;
    private readonly IMountPositioningService _mount;
    private readonly IAstronomicalWindowService _windows;
    private readonly ISunAltitudeProvider _sun;
    private readonly INotificationService _notifications;
    private readonly IClock _clock;
    private readonly Action<string>? _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public SkyFlatSessionRunner(
        ICampaignService campaigns,
        ISkyFlatBatchExecutor executor,
        IMountPositioningService mount,
        IAstronomicalWindowService windows,
        ISunAltitudeProvider sun,
        INotificationService notifications,
        IClock clock,
        Action<string>? log = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _campaigns = campaigns;
        _executor = executor;
        _mount = mount;
        _windows = windows;
        _sun = sun;
        _notifications = notifications;
        _clock = clock;
        _log = log;
        _delay = delay ?? Task.Delay;
    }

    public async Task<SkyFlatSessionResult> RunAsync(SkyFlatSessionRequest request,
        IProgress<SkyFlatSessionProgress>? progress, CancellationToken cancellationToken)
    {
        var p = new SkyFlatSessionProgress();
        var started = _clock.UtcNow;
        var previousAltitude = _sun.GetSunAltitudeDegrees(started);
        var tracker = new FlatFrameTracker(_campaigns, request.CampaignKey, request.Options, _sun, _clock,
            request.SqmReader, _log, _delay);
        IDisposable? saveSubscription = null;
        string? currentFilter = null;
        var endedFilters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var retryAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var windowWait = new WaitTracker(_clock);
        var filterWait = new WaitTracker(_clock);
        var waitEpisodeActive = false;
        string? eventActiveFilter = null;
        var completedFilterEvents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CampaignState? campaign = null;

        void Report(SessionState state, string message, string? wait = null, string? stop = null)
        {
            lock (p)
            {
                p.State = state; p.StatusMessage = message; p.WaitReason = wait; p.StopReason = stop;
                p.CurrentFilter = currentFilter;
                p.SunAltitudeDegrees = previousAltitude;
                if (currentFilter is not null && campaign?.Filters.TryGetValue(currentFilter, out var fp) == true)
                {
                    p.FilterAccepted = fp.Accepted;
                    p.FilterTarget = fp.Target;
                }
                else
                {
                    p.FilterAccepted = 0;
                    p.FilterTarget = 0;
                }
            }
            progress?.Report(p);
            if (request.Options.DetailedLogging) _log?.Invoke($"[{state}] {message}");
        }

        tracker.FrameRecorded += record =>
        {
            lock (p)
            {
                p.MeasuredAdu = record.MedianAdu;
                p.MeasuredHistogramFraction = record.MedianFraction;
                p.ExposureSeconds = record.ExposureSeconds;
                if (record.Campaign is { } c) { p.Accepted = c.TotalAccepted; p.Remaining = c.TotalRemaining; }
            }
            Report(SessionState.Acquiring, $"{record.FilterName}: {record.Reason}");
        };

        async Task EmitAsync(
            SkyFlatSessionEventKind kind,
            CampaignMode eventMode,
            CampaignState? eventCampaign,
            string? filter = null,
            string? waitReason = null,
            string? stopReason = null,
            string? message = null,
            double? sunAltitude = null,
            int? remainingOverride = null,
            Exception? exception = null)
        {
            if (request.EventSink is null) return;
            await request.EventSink.OnEventAsync(new SkyFlatSessionEvent
            {
                Kind = kind,
                CampaignKey = request.CampaignKey,
                Mode = eventMode,
                Campaign = eventCampaign,
                CurrentFilter = filter ?? currentFilter,
                WaitReason = waitReason,
                StopReason = stopReason,
                StatusMessage = message,
                ConfiguredTarget = CampaignMetrics.ConfiguredTarget(request.Filters),
                Remaining = remainingOverride ?? eventCampaign?.TotalRemaining ?? p.Remaining,
                AcceptedThisSession = tracker.CountedThisSession,
                RejectedThisSession = tracker.RejectedThisSession,
                ExposureSeconds = p.ExposureSeconds,
                MeasuredAdu = p.MeasuredAdu,
                MeasuredHistogramFraction = p.MeasuredHistogramFraction,
                SunAltitudeDegrees = sunAltitude,
                Duration = _clock.UtcNow - started,
                Exception = exception
            }, cancellationToken).ConfigureAwait(false);
        }

        SkyFlatSessionResult Result(SessionState state, string reason, CampaignState? c) => new()
        {
            FinalState = state,
            StopReason = reason,
            Campaign = c,
            AcceptedThisSession = tracker.CountedThisSession,
            RejectedThisSession = tracker.RejectedThisSession
        };

        bool DurationExceeded() => (_clock.UtcNow - started).TotalMinutes >= request.MaxDurationMinutes;

        // Evening too bright / morning too dark → retry later; the opposite → done for this session.
        void HandleNotReady(FilterCampaignSettings filter, CampaignMode currentMode, SkyBrightnessVerdict verdict, FlatBatchResult? measured, string source)
        {
            var description = TwilightSkyRules.Describe(currentMode, verdict);
            if (TwilightSkyRules.CanImproveByWaiting(currentMode, verdict))
            {
                var wait = RetryDelay(request, filter, verdict, measured);
                retryAt[filter.FilterName] = _clock.UtcNow + wait;
                _log?.Invoke($"{filter.FilterName} ({source}): {description}. Retry in {wait.TotalSeconds:F0}s.");
            }
            else
            {
                endedFilters[filter.FilterName] = description;
                _log?.Invoke($"{filter.FilterName} ({source}): {description}.");
            }
        }

        // Up to SkyPreCheck.MaxProbes unsaved probes; returns a verdict only when it is certain.
        async Task<(SkyBrightnessVerdict Verdict, double Level)?> PreCheckAsync(FilterCampaignSettings filter, CancellationToken token)
        {
            var exposure = SkyPreCheck.FirstExposure(filter);
            (double Exposure, double Level)? previousProbe = null;
            for (var i = 0; i < SkyPreCheck.MaxProbes; i++)
            {
                var stats = await _executor.ProbeAsync(filter, exposure, token).ConfigureAwait(false);
                if (stats.IsCorrupted || stats.MaxAdu <= 0)
                {
                    _log?.Invoke($"{filter.FilterName}: pre-check probe unusable ({stats.CorruptionReason}); left to NINA.");
                    return null;
                }

                var level = stats.MedianFraction;
                var step = SkyPreCheck.Evaluate(filter, exposure, level, i, previousProbe);
                previousProbe = (exposure, level);
                _log?.Invoke($"{filter.FilterName}: pre-check {exposure:0.###}s → {level:P1}: {step.Reason}.");
                switch (step.Outcome)
                {
                    case PreCheckOutcome.TooBright: return (SkyBrightnessVerdict.TooBright, level);
                    case PreCheckOutcome.TooDim: return (SkyBrightnessVerdict.TooDim, level);
                    case PreCheckOutcome.NeedProbe when step.NextExposureSeconds is { } nextExposure:
                        exposure = nextExposure;
                        continue;
                    default: return null;
                }
            }

            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Report(SessionState.CheckingCampaign, "Evaluating campaign requirement");
            var requirement = await _campaigns.EvaluateRequirementAsync(request.CampaignKey, request.Options, cancellationToken).ConfigureAwait(false);
            var requirementRemaining = CampaignMetrics.FlatsRemaining(requirement, request.Filters);
            if (!requirement.IsRequired)
            {
                await EmitAsync(SkyFlatSessionEventKind.CampaignNotRequired, request.Mode, requirement.Campaign,
                    stopReason: requirement.Reason, message: "No flats required", remainingOverride: requirementRemaining).ConfigureAwait(false);
                Report(SessionState.Completed, "No flats required", stop: requirement.Reason);
                return Result(SessionState.Completed, requirement.Reason, requirement.Campaign);
            }

            // Preflight the current twilight BEFORE announcing Campaign Required or moving the mount,
            // using the altitude sampled at session start.
            var preflightSunAlt = previousAltitude;
            var preflightMode = _windows.ResolveMode(request.Mode, preflightSunAlt, previousAltitude);
            var preflightWindow = WindowFor(request, preflightMode);
            var preflightWindowState = _windows.Evaluate(preflightMode, preflightSunAlt, preflightWindow);

            if (preflightWindowState == AstronomicalWindowState.TooLate)
            {
                var reason = ClosedReason(preflightMode);
                var message = preflightMode == CampaignMode.Evening
                    ? $"Sky-flat session skipped: Sun altitude {preflightSunAlt:F1}° is below the evening window minimum ({preflightWindow.MinSunAltitudeDegrees:F1}°)."
                    : $"Sky-flat session skipped: Sun altitude {preflightSunAlt:F1}° is above the morning window maximum ({preflightWindow.MaxSunAltitudeDegrees:F1}°).";
                Report(SessionState.StoppedByWindow, message, stop: reason);
                await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, preflightMode, requirement.Campaign,
                    stopReason: reason, message: message, sunAltitude: preflightSunAlt,
                    remainingOverride: requirementRemaining).ConfigureAwait(false);
                return Result(SessionState.StoppedByWindow, reason, requirement.Campaign);
            }

            if (preflightMode == CampaignMode.Evening
                && request.SkipLateEveningStart
                && preflightWindowState == AstronomicalWindowState.Open)
            {
                var latestStart = Math.Clamp(
                    request.LatestEveningStartSunAltitudeDegrees,
                    preflightWindow.MinSunAltitudeDegrees,
                    preflightWindow.MaxSunAltitudeDegrees);
                if (preflightSunAlt < latestStart)
                {
                    var message = $"Sky-flat session skipped: evening twilight is already at {preflightSunAlt:F1}°; configured latest start is {latestStart:F1}°.";
                    Report(SessionState.StoppedByWindow, message, stop: SessionStopReasons.EveningStartTooLate);
                    await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, preflightMode, requirement.Campaign,
                        stopReason: SessionStopReasons.EveningStartTooLate, message: message,
                        sunAltitude: preflightSunAlt, remainingOverride: requirementRemaining).ConfigureAwait(false);
                    return Result(SessionState.StoppedByWindow, SessionStopReasons.EveningStartTooLate, requirement.Campaign);
                }
            }

            var requiredCampaign = requirement.IsIncomplete && !requirement.IsExpired && !requirement.IsInvalidated
                ? requirement.Campaign
                : null;
            await EmitAsync(SkyFlatSessionEventKind.CampaignRequired, preflightMode, requiredCampaign,
                stopReason: requirement.Reason, message: $"{requirementRemaining} flats required",
                sunAltitude: preflightSunAlt, remainingOverride: requirementRemaining).ConfigureAwait(false);

            campaign = await _campaigns.GetOrCreateAsync(request.CampaignKey, request.ProfileId, request.Filters, request.Options, cancellationToken).ConfigureAwait(false);
            p.Accepted = campaign.TotalAccepted; p.Remaining = campaign.TotalRemaining;
            Report(SessionState.CheckingEquipment, "Checking equipment");
            if (!_executor.IsCameraConnected) throw new PluginError("Camera is not connected.", ErrorCategory.NonRecoverable);
            if (!_executor.IsFilterWheelConnected) throw new PluginError("Filter wheel is not connected.", ErrorCategory.NonRecoverable);

            var mode = _windows.ResolveMode(request.Mode, _sun.GetSunAltitudeDegrees(_clock.UtcNow), previousAltitude);
            Report(SessionState.CheckingEquipment, $"Mode={mode}; positioning mount if required");
            await _mount.EnsureSafePointingAsync(request.Pointing, cancellationToken).ConfigureAwait(false);
            saveSubscription = _executor.SubscribeSaveConfirmations(tracker.ConfirmSavedAsync);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DurationExceeded())
                {
                    Report(SessionState.StoppedByTimeout, "Max duration reached", stop: SessionStopReasons.MaxDuration);
                    await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, mode, campaign,
                        stopReason: SessionStopReasons.MaxDuration, message: "Max duration reached").ConfigureAwait(false);
                    return Result(SessionState.StoppedByTimeout, SessionStopReasons.MaxDuration, campaign);
                }

                campaign = await _campaigns.GetOrCreateAsync(request.CampaignKey, request.ProfileId, request.Filters, request.Options, cancellationToken).ConfigureAwait(false);
                p.Accepted = campaign.TotalAccepted; p.Remaining = campaign.TotalRemaining;
                if (campaign.IsComplete || campaign.TotalRemaining <= 0)
                {
                    campaign = await _campaigns.MarkCompletedAsync(request.CampaignKey, request.Options, cancellationToken).ConfigureAwait(false);
                    Report(SessionState.Completed, "Campaign complete", stop: SessionStopReasons.Completed);
                    await EmitAsync(SkyFlatSessionEventKind.CampaignCompleted, mode, campaign,
                        stopReason: SessionStopReasons.Completed, message: "Campaign complete").ConfigureAwait(false);
                    _notifications.Success("Sky flat campaign completed.");
                    return Result(SessionState.Completed, SessionStopReasons.Completed, campaign);
                }

                var sunAlt = _sun.GetSunAltitudeDegrees(_clock.UtcNow);
                mode = _windows.ResolveMode(mode, sunAlt, previousAltitude); previousAltitude = sunAlt;
                var window = WindowFor(request, mode);
                var windowState = _windows.Evaluate(mode, sunAlt, window);
                if (windowState == AstronomicalWindowState.TooLate)
                {
                    var reason = ClosedReason(mode);
                    var message = mode == CampaignMode.Evening
                        ? $"Sun altitude {sunAlt:F1}° is below the evening window minimum ({window.MinSunAltitudeDegrees:F1}°) — sky is already too dark for flats."
                        : $"Sun altitude {sunAlt:F1}° is above the morning window maximum ({window.MaxSunAltitudeDegrees:F1}°) — sky is already too bright for flats.";
                    Report(SessionState.StoppedByWindow, message, stop: reason);
                    await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, mode, campaign,
                        stopReason: reason, message: message, sunAltitude: sunAlt).ConfigureAwait(false);
                    return Result(SessionState.StoppedByWindow, reason, campaign);
                }

                if (windowState == AstronomicalWindowState.TooEarly)
                {
                    if (!request.AllowWaitForSky)
                    {
                        Report(SessionState.StoppedByWindow, $"Astronomical window not open yet (sun altitude {sunAlt:F1}°) and waiting is disabled", stop: SessionStopReasons.AstronomicalWindowNotOpenYet);
                        await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, mode, campaign,
                            stopReason: SessionStopReasons.AstronomicalWindowNotOpenYet,
                            message: "Astronomical window not open and waiting disabled", sunAltitude: sunAlt).ConfigureAwait(false);
                        return Result(SessionState.StoppedByWindow, SessionStopReasons.AstronomicalWindowNotOpenYet, campaign);
                    }

                    if (windowWait.ElapsedMinutes(SessionWaitReasons.AstronomicalWindowNotOpenYet) >= request.MaxWaitMinutes)
                    {
                        Report(SessionState.StoppedByWindow, "Waited for the astronomical window to open, but it did not open in time", stop: SessionStopReasons.AstronomicalWindowWaitTimeout);
                        await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, mode, campaign,
                            waitReason: SessionWaitReasons.AstronomicalWindowNotOpenYet,
                            stopReason: SessionStopReasons.AstronomicalWindowWaitTimeout,
                            message: "Astronomical window wait timed out", sunAltitude: sunAlt).ConfigureAwait(false);
                        return Result(SessionState.StoppedByWindow, SessionStopReasons.AstronomicalWindowWaitTimeout, campaign);
                    }

                    var waitMessage = $"Sun altitude {sunAlt:F1}° has not reached the {mode} window [{window.MinSunAltitudeDegrees:F1}°, {window.MaxSunAltitudeDegrees:F1}°] yet";
                    Report(SessionState.WaitingForAstronomicalWindow, waitMessage, SessionWaitReasons.AstronomicalWindowNotOpenYet);
                    if (!waitEpisodeActive)
                    {
                        await EmitAsync(SkyFlatSessionEventKind.BeforeWait, mode, campaign,
                            waitReason: SessionWaitReasons.AstronomicalWindowNotOpenYet,
                            message: waitMessage, sunAltitude: sunAlt).ConfigureAwait(false);
                        waitEpisodeActive = true;
                    }

                    await _delay(WindowPollInterval, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                windowWait.Reset();

                Report(SessionState.SelectingFilter, "Selecting next filter");
                CampaignState active = campaign;
                var runnable = request.Filters
                    .Where(f => f.Enabled && !endedFilters.ContainsKey(f.FilterName)
                        && active.Filters.TryGetValue(f.FilterName, out var fp) && fp.IsIncomplete)
                    .ToList();
                if (runnable.Count == 0)
                {
                    var noneReason = endedFilters.Count > 0 ? SessionStopReasons.NoFilterFeasible : SessionStopReasons.NoFilters;
                    var detail = endedFilters.Count > 0
                        ? "Every remaining filter is done for this session: " + string.Join("; ", endedFilters.Select(kv => $"{kv.Key}: {kv.Value}"))
                        : "No enabled incomplete filter remains";
                    var finalState = endedFilters.Count > 0 ? SessionState.StoppedByWindow : SessionState.Completed;
                    Report(finalState, detail, stop: noneReason);
                    await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, mode, campaign,
                        stopReason: noneReason, message: detail, sunAltitude: sunAlt).ConfigureAwait(false);
                    return Result(finalState, noneReason, campaign);
                }

                var ordered = FilterOrdering.Order(request.Strategy, runnable, campaign, mode, sunAlt);
                var now = _clock.UtcNow;
                bool Ready(FilterCampaignSettings f) => !retryAt.TryGetValue(f.FilterName, out var at) || at <= now;
                var strict = FilterOrdering.IsStrict(request.Strategy);
                var next = strict
                    ? (Ready(ordered[0]) ? ordered[0] : null)
                    : ordered.FirstOrDefault(Ready);

                if (next is null)
                {
                    // Strict order: the head filter is not ready yet. Flexible order: no filter is ready.
                    var waitFor = strict ? ordered[0] : ordered.OrderBy(f => retryAt[f.FilterName]).First();
                    if (!request.AllowWaitForSky || request.WhenNoFilterFeasible != WhenNoFilterFeasibleAction.Wait)
                    {
                        var msg = $"The sky is not ready yet for {waitFor.FilterName} and waiting is disabled.";
                        if (request.WhenNoFilterFeasible == WhenNoFilterFeasibleAction.Fail)
                            throw new PluginError(msg, ErrorCategory.Session);
                        Report(SessionState.StoppedByWindow, msg, stop: SessionStopReasons.NoFilterFeasible);
                        await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, mode, campaign,
                            stopReason: SessionStopReasons.NoFilterFeasible, message: msg, sunAltitude: sunAlt).ConfigureAwait(false);
                        return Result(SessionState.StoppedByWindow, SessionStopReasons.NoFilterFeasible, campaign);
                    }

                    if (filterWait.ElapsedMinutes(SessionWaitReasons.FilterNotFeasible) >= request.MaxWaitMinutes)
                    {
                        Report(SessionState.StoppedByWindow, $"Waited for the sky to become usable for {waitFor.FilterName}, but it did not in time", stop: SessionStopReasons.NoFilterFeasibleWaitTimeout);
                        await EmitAsync(SkyFlatSessionEventKind.SessionIncomplete, mode, campaign,
                            filter: waitFor.FilterName,
                            waitReason: SessionWaitReasons.FilterNotFeasible,
                            stopReason: SessionStopReasons.NoFilterFeasibleWaitTimeout,
                            message: "No filter became usable in time", sunAltitude: sunAlt).ConfigureAwait(false);
                        return Result(SessionState.StoppedByWindow, SessionStopReasons.NoFilterFeasibleWaitTimeout, campaign);
                    }

                    var delay = retryAt[waitFor.FilterName] - now;
                    if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);
                    currentFilter = waitFor.FilterName;
                    var waitMessage = $"Sky not ready yet for {waitFor.FilterName}; retry in {delay.TotalSeconds:F0}s";
                    Report(SessionState.WaitingForFilter, waitMessage, SessionWaitReasons.FilterNotFeasible);
                    if (!waitEpisodeActive)
                    {
                        await EmitAsync(SkyFlatSessionEventKind.BeforeWait, mode, campaign,
                            filter: waitFor.FilterName, waitReason: SessionWaitReasons.FilterNotFeasible,
                            message: waitMessage, sunAltitude: sunAlt).ConfigureAwait(false);
                        waitEpisodeActive = true;
                    }

                    await _delay(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                filterWait.Reset();
                if (waitEpisodeActive)
                {
                    await EmitAsync(SkyFlatSessionEventKind.AfterWait, mode, campaign,
                        filter: next.FilterName, message: "Twilight wait complete; resuming flats",
                        sunAltitude: sunAlt).ConfigureAwait(false);
                    waitEpisodeActive = false;
                }

                currentFilter = next.FilterName;
                if (!string.Equals(eventActiveFilter, next.FilterName, StringComparison.OrdinalIgnoreCase))
                {
                    eventActiveFilter = next.FilterName;
                    await EmitAsync(SkyFlatSessionEventKind.BeforeFilter, mode, campaign,
                        filter: next.FilterName, message: $"Starting flats for {next.FilterName}",
                        sunAltitude: sunAlt).ConfigureAwait(false);
                }

                if (request.PreCheckSky)
                {
                    Report(SessionState.CheckingSky, $"Checking the sky for {next.FilterName} before NINA's exposure search");
                    var pre = await PreCheckAsync(next, cancellationToken).ConfigureAwait(false);
                    if (pre is { } preVerdict)
                    {
                        HandleNotReady(next, mode, preVerdict.Verdict, new FlatBatchResult { LastMeanFraction = preVerdict.Level }, "pre-check");
                        continue;
                    }
                }

                // ---- One native Twilight Sky Flats batch for this filter ----
                var remaining = campaign.Filters[next.FilterName].Remaining;
                using var batchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var gate = tracker.BeginBatch(next, remaining, mode, batchCts);
                var savedBefore = tracker.SavedThisSession;
                Report(SessionState.Acquiring, $"NINA Twilight Sky Flats: {next.FilterName}, {remaining} remaining");

                string? batchStop = null;
                FlatBatchResult? result = null;
                Exception? batchError = null;
                var batchTask = _executor.RunBatchAsync(new FlatBatchRequest
                {
                    Filter = next,
                    Count = remaining,
                    Mode = mode,
                    CampaignId = campaign.CampaignId,
                    CampaignKey = request.CampaignKey,
                    Dither = request.DitherBetweenFrames,
                    Gate = gate
                }, batchCts.Token);

                while (!batchTask.IsCompleted && !batchCts.IsCancellationRequested)
                {
                    await Task.WhenAny(batchTask, _delay(BatchMonitorInterval, batchCts.Token)).ConfigureAwait(false);
                    if (batchTask.IsCompleted || batchCts.IsCancellationRequested) break;
                    var altNow = _sun.GetSunAltitudeDegrees(_clock.UtcNow);
                    if (_windows.Evaluate(mode, altNow, window) == AstronomicalWindowState.TooLate)
                    {
                        batchStop = ClosedReason(mode);
                        _log?.Invoke($"Twilight window closed during {next.FilterName} (sun {altNow:F1}°); stopping NINA Sky Flats.");
                        batchCts.Cancel();
                    }
                    else if (DurationExceeded())
                    {
                        batchStop = SessionStopReasons.MaxDuration;
                        batchCts.Cancel();
                    }
                }

                try
                {
                    result = await batchTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Stopped by the window monitor, max duration, or repeated rejections.
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    batchError = ex;
                }

                Report(SessionState.ConfirmingSaves, $"Waiting for NINA to confirm {tracker.PendingCount} saved file(s)");
                if (!await tracker.WaitForPendingAsync(TimeSpan.FromSeconds(PluginIdentity.SaveConfirmationTimeoutSeconds), cancellationToken).ConfigureAwait(false))
                {
                    _log?.Invoke($"{tracker.PendingCount} forwarded flat(s) not confirmed as written yet; they are not counted unless NINA confirms them later.");
                }

                campaign = await _campaigns.GetOrCreateAsync(request.CampaignKey, request.ProfileId, request.Filters, request.Options, cancellationToken).ConfigureAwait(false);
                p.Accepted = campaign.TotalAccepted; p.Remaining = campaign.TotalRemaining;
                var filterComplete = campaign.Filters.TryGetValue(next.FilterName, out var progressNow) && progressNow.IsComplete;
                if (filterComplete && completedFilterEvents.Add(next.FilterName))
                {
                    await EmitAsync(SkyFlatSessionEventKind.AfterFilter, mode, campaign,
                        filter: next.FilterName, message: $"{next.FilterName} flats complete", sunAltitude: sunAlt).ConfigureAwait(false);
                }

                if (batchError is not null)
                {
                    if (request.OnFilterError == OnFilterErrorAction.Stop) throw batchError;
                    _log?.Invoke($"Filter error on {next.FilterName}: {batchError.Message}");
                    endedFilters[next.FilterName] = $"error: {batchError.Message}";
                    currentFilter = null;
                    continue;
                }

                if (batchStop is not null || filterComplete) continue;

                if (gate.StoppedForRejections)
                {
                    endedFilters[next.FilterName] = $"{request.Options.MaxRejectedAttemptsPerFilter} consecutive frames rejected before save";
                    continue;
                }

                if (gate.Forwarded > 0 && tracker.SavedThisSession == savedBefore)
                {
                    endedFilters[next.FilterName] = "NINA did not confirm any saved file";
                    continue;
                }

                var attempted = gate.Forwarded + gate.Rejected;
                if (result is { NativeFailure: false } && attempted >= remaining)
                {
                    // NINA finished the batch; some frames were refused or are still unconfirmed. Next loop retries.
                    continue;
                }

                // NINA stopped early: its exposure search failed, or (NINA 3.2.0.9001) its loop ended
                // because the predicted exposure left [min, max].
                HandleNotReady(next, mode, Classify(mode, next, result), result, "NINA Sky Flats");
            }
        }
        catch (OperationCanceledException)
        {
            Report(SessionState.Cancelled, "Cancelled", stop: SessionStopReasons.Cancelled);
            var req = await _campaigns.EvaluateRequirementAsync(request.CampaignKey, request.Options, CancellationToken.None).ConfigureAwait(false);
            return Result(SessionState.Cancelled, SessionStopReasons.Cancelled, req.Campaign);
        }
        catch (Exception ex)
        {
            Report(SessionState.Faulted, ex.Message, stop: SessionStopReasons.Faulted);
            try
            {
                await EmitAsync(SkyFlatSessionEventKind.Error, request.Mode, campaign,
                    stopReason: SessionStopReasons.Faulted, message: ex.Message, exception: ex).ConfigureAwait(false);
            }
            catch (Exception eventEx)
            {
                _log?.Invoke($"Error event hook failed: {eventEx.Message}");
            }
            _notifications.Error(ex.Message);
            throw;
        }
        finally
        {
            try { await _mount.RestoreIfRequestedAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { _log?.Invoke($"Restore pointing failed: {ex.Message}"); }
            ReleaseSubscription(tracker, saveSubscription);
        }
    }

    /// <summary>
    /// Direction of NINA's stop. A measured mean outside tolerance tells it directly; otherwise
    /// (mean within tolerance, or NINA 3.2.0.9001's silent loop exit) twilight drift decides.
    /// </summary>
    public static SkyBrightnessVerdict Classify(CampaignMode mode, FilterCampaignSettings filter, FlatBatchResult? result)
    {
        if (result?.LastMeanFraction is { } mean && mean > 0)
        {
            var target = filter.TargetHistogramFraction;
            var tol = target * filter.TargetToleranceFraction;
            if (mean > target + tol) return SkyBrightnessVerdict.TooBright;
            if (mean < target - tol) return SkyBrightnessVerdict.TooDim;
        }

        return TwilightSkyRules.DriftDirection(mode);
    }

    public static TimeSpan RetryDelay(SkyFlatSessionRequest request, FilterCampaignSettings filter, SkyBrightnessVerdict verdict, FlatBatchResult? result)
    {
        var min = Math.Max(PluginIdentity.MinimumRetryWaitSeconds, request.MinProbeWaitSeconds);
        var max = Math.Max(min, request.MaxProbeWaitSeconds);
        if (!request.AdaptiveProbeWait) return TimeSpan.FromSeconds(min);

        // log2 distance between what NINA measured and the target. Saturated or black frames carry
        // no usable ratio: assume far away. 8× (distance 3) reaches the maximum delay.
        var target = Math.Max(1e-6, filter.TargetHistogramFraction);
        double distance = 3;
        if (result?.LastMeanFraction is { } mean && mean > 0.001 && mean < 0.9)
        {
            distance = Math.Abs(Math.Log2(verdict == SkyBrightnessVerdict.TooBright ? mean / target : target / mean));
        }

        return TimeSpan.FromSeconds(min + (max - min) * Math.Clamp(distance / 3.0, 0, 1));
    }

    private void ReleaseSubscription(FlatFrameTracker tracker, IDisposable? subscription)
    {
        if (subscription is null) return;
        if (tracker.PendingCount == 0)
        {
            subscription.Dispose();
            return;
        }

        // NINA may still be writing forwarded frames (e.g. after a cancel). Keep listening for a
        // while so a file that does get written is still counted; never block the sequencer for it.
        _ = Task.Run(async () =>
        {
            try
            {
                await tracker.WaitForPendingAsync(TimeSpan.FromMinutes(PluginIdentity.LateSaveConfirmationWindowMinutes), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Late save confirmation wait failed: {ex.Message}");
            }
            finally
            {
                subscription.Dispose();
            }
        });
    }

    private static AstronomicalWindowOptions WindowFor(SkyFlatSessionRequest request, CampaignMode mode)
        => mode == CampaignMode.Morning ? request.Options.MorningWindow : request.Options.EveningWindow;

    private static string ClosedReason(CampaignMode mode)
        => mode == CampaignMode.Evening ? SessionStopReasons.EveningSkyTooDark : SessionStopReasons.MorningSkyTooBright;

    private sealed class WaitTracker
    {
        private readonly IClock _clock; private string? _reason; private DateTime _started;
        public WaitTracker(IClock clock) => _clock = clock;
        public double ElapsedMinutes(string reason)
        {
            var now = _clock.UtcNow;
            if (!string.Equals(_reason, reason, StringComparison.Ordinal)) { _reason = reason; _started = now; return 0; }
            return (now - _started).TotalMinutes;
        }
        public void Reset() => _reason = null;
    }
}
