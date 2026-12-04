using FluentAssertions;
using SkyFlatCampaignManager.Core.Astronomy;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Errors;
using SkyFlatCampaignManager.Core.Equipment;
using SkyFlatCampaignManager.Core.Notifications;
using Xunit;

namespace SkyFlatCampaignManager.UnitTests;

public class SkyFlatSessionRunnerTests
{
    private sealed class Harness
    {
        public TestClock Clock { get; } = new();
        public MemoryFileSystem Fs { get; } = new();
        public FakeSkyFlatExecutor Executor { get; set; } = new();
        public CountingMount Mount { get; } = new();
        public RecordingSink Sink { get; } = new();
        public Func<DateTime, double> Sun { get; set; } = _ => -6;
        public string Key { get; } = "k" + Guid.NewGuid().ToString("N");

        public CampaignService Campaigns() => new(new JsonCampaignRepository(Fs, "/state"), Clock);

        public SkyFlatSessionRunner Runner() => new(
            Campaigns(),
            Executor,
            Mount,
            new AstronomicalWindowService(),
            new ApproximateSunAltitudeProvider(overrideCalc: t => Sun(t)),
            new NullNotificationService(),
            Clock,
            delay: (t, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Clock.UtcNow += t;
                return Task.CompletedTask;
            });

        public SkyFlatSessionRequest Request(
            CampaignMode mode,
            FilterOrderStrategyKind strategy,
            IReadOnlyList<FilterCampaignSettings> filters,
            bool allowWait = true,
            bool skipLateEvening = false,
            Func<double?>? sqm = null) => new()
        {
            CampaignKey = Key,
            ProfileId = "p1",
            Mode = mode,
            Strategy = strategy,
            MaxDurationMinutes = 90,
            AllowWaitForSky = allowWait,
            MaxWaitMinutes = 45,
            SkipLateEveningStart = skipLateEvening,
            Options = new CampaignOptions(),
            Filters = filters,
            EventSink = Sink,
            SqmReader = sqm
        };

        public async Task<CampaignState> State()
            => (await Campaigns().EvaluateRequirementAsync(Key, new CampaignOptions())).Campaign!;
    }

    private static FilterCampaignSettings Filter(string name, int target, int eve, int morn, int priority = 100) => new()
    {
        FilterName = name,
        Enabled = true,
        TargetCount = target,
        MinimumAcceptableCount = Math.Max(1, target / 2),
        ManualEveningOrder = eve,
        ManualMorningOrder = morn,
        Priority = priority,
        TargetHistogramFraction = 0.5,
        TargetToleranceFraction = 0.1,
        MinExposureSeconds = 0.5,
        MaxExposureSeconds = 30
    };

    private static FakeBatch Good(int n, FakeBatchEnd end = FakeBatchEnd.Normal, Action? after = null)
        => new() { Frames = Enumerable.Range(0, n).Select(_ => new FakeFrame()).ToList(), End = end, AfterFrames = after };

    // ---------------------------------------------------------------- manual order

    [Fact]
    public async Task Manual_evening_order_is_followed()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 2, eve: 3, morn: 1), Filter("Ha", 2, eve: 1, morn: 3), Filter("R", 2, eve: 2, morn: 2) };

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        result.FinalState.Should().Be(SessionState.Completed);
        h.Executor.Batches.Select(b => b.Filter).Should().Equal("Ha", "R", "L");
    }

    [Fact]
    public async Task Manual_morning_order_is_followed()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 2, eve: 3, morn: 1), Filter("Ha", 2, eve: 1, morn: 3), Filter("R", 2, eve: 2, morn: 2) };

        await h.Runner().RunAsync(h.Request(CampaignMode.Morning, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        h.Executor.Batches.Select(b => b.Filter).Should().Equal("L", "R", "Ha");
    }

    [Fact]
    public async Task Manual_waits_for_the_next_filter_instead_of_jumping_ahead()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 1, eve: 1, morn: 1), Filter("Ha", 1, eve: 2, morn: 2) };
        // Evening, L still too bright (NINA's search failed with mean above tolerance): wait for it.
        h.Executor.Script("L", new FakeBatch { End = FakeBatchEnd.NativeFailure, LastMeanFraction = 0.95 }, Good(1));

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        result.FinalState.Should().Be(SessionState.Completed);
        h.Executor.Batches.Select(b => b.Filter).Should().Equal("L", "L", "Ha");
        h.Sink.Events.Should().Contain(e => e.Kind == SkyFlatSessionEventKind.BeforeWait && e.WaitReason == SessionWaitReasons.FilterNotFeasible);
    }

    [Fact]
    public async Task Adaptive_may_use_another_ready_filter_while_one_is_not_ready()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 1, eve: 1, morn: 1), Filter("Ha", 1, eve: 2, morn: 2) };
        h.Executor.Script("L", new FakeBatch { End = FakeBatchEnd.NativeFailure, LastMeanFraction = 0.95 }, Good(1));

        await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Adaptive, filters), null, CancellationToken.None);

        h.Executor.Batches.Select(b => b.Filter).Should().Equal("L", "Ha", "L");
    }

    [Fact]
    public async Task Manual_skips_a_filter_only_when_twilight_has_passed_it()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 1, eve: 1, morn: 1), Filter("Ha", 1, eve: 2, morn: 2) };
        // Evening, L already too dark at max exposure: done for this session, not retried.
        h.Executor.Script("L", new FakeBatch { End = FakeBatchEnd.NativeFailure, LastMeanFraction = 0.05 });

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        h.Executor.Batches.Select(b => b.Filter).Should().Equal("L", "Ha");
        result.StopReason.Should().Be(SessionStopReasons.NoFilterFeasible);
        (await h.State()).Filters["L"].Accepted.Should().Be(0);
    }

    // ---------------------------------------------------------------- counting

    [Fact]
    public async Task Interruption_restart_and_evening_to_morning_resume_count_exactly_once()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 3, eve: 1, morn: 2), Filter("Ha", 2, eve: 2, morn: 1) };
        var closeAt = h.Clock.UtcNow.AddMinutes(10);
        h.Sun = t => t < closeAt ? -6 : -13;
        // Evening: two L flats, then the window closes during the batch.
        h.Executor.Script("L", Good(2, FakeBatchEnd.RunUntilCancelled));

        var evening = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        evening.FinalState.Should().Be(SessionState.StoppedByWindow);
        evening.StopReason.Should().Be(SessionStopReasons.EveningSkyTooDark);
        evening.AcceptedThisSession.Should().Be(2);
        (await h.State()).Filters["L"].Accepted.Should().Be(2);

        // "Restart NINA": new executor, new services, same files. Morning order: Ha first, then L.
        var morningExecutor = new FakeSkyFlatExecutor();
        h.Executor = morningExecutor;
        h.Sun = _ => -6;
        var morning = await h.Runner().RunAsync(h.Request(CampaignMode.Morning, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        morning.FinalState.Should().Be(SessionState.Completed);
        morningExecutor.Batches.Should().Equal(("Ha", 2), ("L", 1));
        morning.AcceptedThisSession.Should().Be(3);
        var state = await h.State();
        state.Filters["L"].Accepted.Should().Be(3);
        state.Filters["Ha"].Accepted.Should().Be(2);
        state.SavedFlats.Should().HaveCount(5);
        state.SavedFlats.Select(f => f.Path).Should().OnlyHaveUniqueItems();
        state.SavedFlats.Should().OnlyContain(f => f.CountedTowardTarget);
    }

    [Fact]
    public async Task Rejected_frames_are_never_saved_nor_counted()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 1, 1, 1) };
        h.Executor.Script("L", new FakeBatch
        {
            Frames =
            {
                new FakeFrame(MedianFraction: 0.30),             // median outside 50% ±10%
                new FakeFrame(MedianFraction: 0.50, Saturated: 0.05), // saturation over 1%
                new FakeFrame(Filter: "R"),                      // wrong filter
                new FakeFrame()                                  // good
            }
        });

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        h.Executor.FramesOffered.Should().Be(4);
        h.Executor.WrittenFiles.Should().HaveCount(1);
        result.AcceptedThisSession.Should().Be(1);
        result.RejectedThisSession.Should().Be(3);
        var state = await h.State();
        state.Filters["L"].Accepted.Should().Be(1);
        state.Filters["L"].Rejected.Should().Be(3);
        state.SavedFlats.Should().ContainSingle();
    }

    [Fact]
    public async Task A_failed_save_is_not_counted()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 2, 1, 1) };
        h.Executor.Script("L", new FakeBatch { Frames = { new FakeFrame(SaveSucceeds: false), new FakeFrame(SaveSucceeds: false) } });

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        result.AcceptedThisSession.Should().Be(0);
        (await h.State()).Filters["L"].Accepted.Should().Be(0);
        (await h.State()).SavedFlats.Should().BeEmpty();
        h.Executor.Batches.Should().ContainSingle("a filter whose saves are never confirmed is not retried in a loop");
    }

    [Fact]
    public async Task Native_loop_counter_is_ignored_on_a_silent_early_exit()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 5, 1, 1), Filter("Ha", 1, 2, 2) };
        // NINA 3.2.0.9001: loop "completes" after 2 frames because the predicted exposure exceeded max.
        h.Executor.Script("L", Good(2, FakeBatchEnd.SilentEarlyExit));

        await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        var state = await h.State();
        state.Filters["L"].Accepted.Should().Be(2);
        h.Executor.Batches.Should().Equal(("L", 5), ("Ha", 1));
    }

    [Fact]
    public async Task Gate_does_not_forward_more_frames_than_remaining()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 2, 1, 1) };
        h.Executor.Script("L", Good(4));

        await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        h.Executor.WrittenFiles.Should().HaveCount(2);
        (await h.State()).Filters["L"].Accepted.Should().Be(2);
    }

    [Fact]
    public async Task Repeated_rejections_park_the_filter_and_the_session_continues()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 1, 1, 1), Filter("Ha", 1, 2, 2) };
        h.Executor.Script("L", new FakeBatch { Frames = Enumerable.Range(0, 20).Select(_ => new FakeFrame(Saturated: 0.2)).ToList() });

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        // L stops as soon as the limit is reached (8 frames, none written); Ha then takes its 1 frame.
        h.Executor.FramesOffered.Should().Be(new CampaignOptions().MaxRejectedAttemptsPerFilter + 1);
        h.Executor.WrittenFiles.Should().ContainSingle().Which.Should().Contain("/Ha/");
        h.Executor.Batches.Select(b => b.Filter).Should().Equal("L", "Ha");
        result.StopReason.Should().Be(SessionStopReasons.NoFilterFeasible);
    }

    [Fact]
    public async Task Cancellation_keeps_confirmed_flats_and_returns_cleanly()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 5, 1, 1) };
        using var cts = new CancellationTokenSource();
        h.Executor.Script("L", Good(2, FakeBatchEnd.RunUntilCancelled, after: cts.Cancel));

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, cts.Token);

        result.FinalState.Should().Be(SessionState.Cancelled);
        (await h.State()).Filters["L"].Accepted.Should().Be(2);
        h.Mount.RestoreCalls.Should().Be(1);
        h.Executor.ActiveSubscriptions.Should().Be(0);
    }

    [Fact]
    public async Task Missing_or_failing_sqm_never_blocks_flats_and_a_reading_is_recorded()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 1, 1, 1) };
        var failing = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters,
            sqm: () => throw new InvalidOperationException("SQM disconnected")), null, CancellationToken.None);
        failing.FinalState.Should().Be(SessionState.Completed);
        (await h.State()).SavedFlats.Single().SqmMagnitudes.Should().BeNull();

        var h2 = new Harness();
        await h2.Runner().RunAsync(h2.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters, sqm: () => 18.7), null, CancellationToken.None);
        (await h2.State()).SavedFlats.Single().SqmMagnitudes.Should().Be(18.7);
    }

    // ---------------------------------------------------------------- pre-check

    [Fact]
    public async Task Pre_check_skips_nina_search_when_evening_sky_is_too_bright_and_retries_cheaply()
    {
        var h = new Harness();
        var bright = true;
        h.Executor.ProbeLevel = (_, _) => bright ? 0.97 : 0.5;
        var filters = new[] { Filter("L", 1, 1, 1) };
        var probesBeforeRetry = 0;
        h.Sink.OnEvent = e =>
        {
            if (e.Kind == SkyFlatSessionEventKind.BeforeWait) { probesBeforeRetry = h.Executor.Probes.Count; bright = false; }
            return Task.CompletedTask;
        };

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        result.FinalState.Should().Be(SessionState.Completed);
        probesBeforeRetry.Should().Be(1, "one probe at the minimum exposure proves the sky is too bright");
        h.Executor.Probes[0].Exposure.Should().Be(0.5);
        h.Executor.Batches.Should().ContainSingle("NINA's exposure search only runs once the sky is usable");
    }

    [Fact]
    public async Task Pre_check_ends_a_filter_that_is_already_too_dark_in_the_evening_without_nina_search()
    {
        var h = new Harness();
        // Bias-dominated frames: 2% at 0.5 s, 4% at the extrapolated 12.5 s → needs ~156 s > 30 s max.
        h.Executor.ProbeLevel = (filter, exposure) => filter == "L" ? (exposure < 1 ? 0.02 : 0.04) : 0.5;
        var filters = new[] { Filter("L", 1, 1, 1), Filter("Ha", 1, 2, 2) };

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        var lProbes = h.Executor.Probes.Where(p => p.Filter == "L").Select(p => p.Exposure).ToList();
        lProbes.Should().HaveCount(2);
        lProbes[0].Should().Be(0.5);
        lProbes[1].Should().BeApproximately(12.5, 1e-6);
        h.Executor.Batches.Select(b => b.Filter).Should().Equal("Ha");
        result.StopReason.Should().Be(SessionStopReasons.NoFilterFeasible);
        (await h.State()).Filters["L"].Accepted.Should().Be(0);
    }

    [Fact]
    public async Task Pre_check_detects_a_camera_level_that_does_not_scale_with_exposure()
    {
        var h = new Harness();
        h.Executor.ProbeLevel = (filter, _) => filter == "L" ? 0.076 : 0.5; // simulator default Mean 5000
        var filters = new[] { Filter("L", 1, 1, 1), Filter("Ha", 1, 2, 2) };

        await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        h.Executor.Probes.Count(p => p.Filter == "L").Should().Be(2);
        h.Executor.Batches.Select(b => b.Filter).Should().Equal("Ha");
    }

    [Fact]
    public async Task Pre_check_probes_are_never_saved_or_counted()
    {
        var h = new Harness();
        await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, new[] { Filter("L", 2, 1, 1) }), null, CancellationToken.None);

        h.Executor.Probes.Should().NotBeEmpty();
        h.Executor.WrittenFiles.Should().HaveCount(2);
        (await h.State()).Filters["L"].Accepted.Should().Be(2);
    }

    // ---------------------------------------------------------------- twilight window

    [Fact]
    public async Task Too_early_waits_then_runs_with_one_wait_episode()
    {
        var h = new Harness();
        var opensAt = h.Clock.UtcNow.AddMinutes(5);
        h.Sun = t => t < opensAt ? 2 : -4; // evening: above the -1° maximum until opensAt
        var filters = new[] { Filter("L", 1, 1, 1) };

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        result.FinalState.Should().Be(SessionState.Completed);
        h.Sink.Events.Count(e => e.Kind == SkyFlatSessionEventKind.BeforeWait).Should().Be(1);
        h.Sink.Events.Count(e => e.Kind == SkyFlatSessionEventKind.AfterWait).Should().Be(1);
    }

    [Fact]
    public async Task Too_early_without_waiting_stops_before_any_acquisition()
    {
        var h = new Harness { Sun = _ => 2 };
        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) }, allowWait: false), null, CancellationToken.None);

        result.StopReason.Should().Be(SessionStopReasons.AstronomicalWindowNotOpenYet);
        h.Executor.Batches.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CampaignMode.Evening, -14, SessionStopReasons.EveningSkyTooDark)]
    [InlineData(CampaignMode.Morning, 0, SessionStopReasons.MorningSkyTooBright)]
    public async Task Window_already_passed_stops_immediately_even_when_waiting_is_allowed(CampaignMode mode, double sun, string reason)
    {
        var h = new Harness { Sun = _ => sun };
        var result = await h.Runner().RunAsync(h.Request(mode, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) }), null, CancellationToken.None);

        result.FinalState.Should().Be(SessionState.StoppedByWindow);
        result.StopReason.Should().Be(reason);
        h.Executor.Batches.Should().BeEmpty();
        h.Mount.EnsureCalls.Should().Be(0);
        h.Sink.Events.Select(e => e.Kind).Should().Equal(SkyFlatSessionEventKind.SessionIncomplete);
        h.Sink.Events.Single().Remaining.Should().Be(1);
    }

    [Fact]
    public async Task Custom_window_bounds_from_the_options_are_used()
    {
        var h = new Harness { Sun = _ => -9 };
        var request = h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) });
        var custom = new SkyFlatSessionRequest
        {
            CampaignKey = request.CampaignKey, ProfileId = request.ProfileId, Mode = request.Mode, Strategy = request.Strategy,
            Filters = request.Filters, EventSink = request.EventSink, SkipLateEveningStart = false,
            Options = new CampaignOptions { EveningWindow = AstronomicalWindowOptions.Create(-8, -3) }
        };

        var result = await h.Runner().RunAsync(custom, null, CancellationToken.None);

        result.StopReason.Should().Be(SessionStopReasons.EveningSkyTooDark, "-9° is below the configured -8° minimum");
        h.Executor.Batches.Should().BeEmpty();
    }

    [Fact]
    public async Task Window_closing_mid_batch_stops_nina_and_keeps_saved_flats()
    {
        var h = new Harness();
        var closeAt = h.Clock.UtcNow.AddMinutes(3);
        h.Sun = t => t < closeAt ? -6 : -12.5;
        var filters = new[] { Filter("L", 10, 1, 1), Filter("Ha", 5, 2, 2) };
        h.Executor.Script("L", Good(3, FakeBatchEnd.RunUntilCancelled));

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        result.StopReason.Should().Be(SessionStopReasons.EveningSkyTooDark);
        h.Executor.Batches.Should().ContainSingle();
        (await h.State()).Filters["L"].Accepted.Should().Be(3);
        h.Sink.Events.Last().Kind.Should().Be(SkyFlatSessionEventKind.SessionIncomplete);
    }

    [Fact]
    public async Task Late_evening_start_is_skipped_before_mount_or_campaign_hook()
    {
        var h = new Harness { Sun = _ => -11 };
        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) }, skipLateEvening: true), null, CancellationToken.None);

        result.StopReason.Should().Be(SessionStopReasons.EveningStartTooLate);
        h.Mount.EnsureCalls.Should().Be(0);
        h.Executor.Batches.Should().BeEmpty();
        h.Sink.Events.Select(e => e.Kind).Should().Equal(SkyFlatSessionEventKind.SessionIncomplete);
    }

    [Fact]
    public async Task Late_evening_cutoff_can_be_disabled_and_does_not_apply_in_the_morning()
    {
        var evening = new Harness { Sun = _ => -11 };
        (await evening.Runner().RunAsync(evening.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) }, skipLateEvening: false), null, CancellationToken.None))
            .FinalState.Should().Be(SessionState.Completed);

        var morning = new Harness { Sun = _ => -11 };
        (await morning.Runner().RunAsync(morning.Request(CampaignMode.Morning, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) }, skipLateEvening: true), null, CancellationToken.None))
            .FinalState.Should().Be(SessionState.Completed);
    }

    // ---------------------------------------------------------------- events & errors

    [Fact]
    public async Task Events_are_emitted_in_blocking_order_and_hooks_finish_before_acquisition()
    {
        var h = new Harness();
        var batchesWhenRequiredHookRan = -1;
        h.Sink.OnEvent = e =>
        {
            if (e.Kind == SkyFlatSessionEventKind.CampaignRequired) batchesWhenRequiredHookRan = h.Executor.Batches.Count;
            return Task.CompletedTask;
        };

        var result = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) }), null, CancellationToken.None);

        result.Campaign!.IsComplete.Should().BeTrue();
        batchesWhenRequiredHookRan.Should().Be(0);
        h.Sink.Events.Select(e => e.Kind).Should().Equal(
            SkyFlatSessionEventKind.CampaignRequired,
            SkyFlatSessionEventKind.BeforeFilter,
            SkyFlatSessionEventKind.AfterFilter,
            SkyFlatSessionEventKind.CampaignCompleted);
        h.Sink.Events.First().Remaining.Should().Be(1);
        h.Sink.Events.Last().Remaining.Should().Be(0);
    }

    [Fact]
    public async Task Current_campaign_emits_only_not_required()
    {
        var h = new Harness();
        var filters = new[] { Filter("L", 1, 1, 1) };
        await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);
        h.Sink.Events.Clear();

        var again = await h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, filters), null, CancellationToken.None);

        again.FinalState.Should().Be(SessionState.Completed);
        h.Sink.Events.Select(e => e.Kind).Should().Equal(SkyFlatSessionEventKind.CampaignNotRequired);
    }

    [Fact]
    public async Task Disconnected_camera_faults_with_error_event()
    {
        var h = new Harness();
        h.Executor.IsCameraConnected = false;

        var act = () => h.Runner().RunAsync(h.Request(CampaignMode.Evening, FilterOrderStrategyKind.Manual, new[] { Filter("L", 1, 1, 1) }), null, CancellationToken.None);

        await act.Should().ThrowAsync<PluginError>();
        h.Sink.Events.Last().Kind.Should().Be(SkyFlatSessionEventKind.Error);
    }

    // ---------------------------------------------------------------- classification

    [Theory]
    [InlineData(CampaignMode.Evening, 0.95, true)]   // too bright at dusk → wait
    [InlineData(CampaignMode.Evening, 0.05, false)]  // too dim at dusk → done
    [InlineData(CampaignMode.Morning, 0.05, true)]   // too dim at dawn → wait
    [InlineData(CampaignMode.Morning, 0.95, false)]  // too bright at dawn → done
    public void Native_stop_is_classified_direction_aware(CampaignMode mode, double mean, bool canWait)
    {
        var verdict = SkyFlatSessionRunner.Classify(mode, Filter("L", 1, 1, 1), new FlatBatchResult { NativeFailure = true, LastMeanFraction = mean });
        Core.Acquisition.TwilightSkyRules.CanImproveByWaiting(mode, verdict).Should().Be(canWait);
    }

    [Fact]
    public void Unknown_stop_direction_follows_twilight_drift()
    {
        SkyFlatSessionRunner.Classify(CampaignMode.Evening, Filter("L", 1, 1, 1), new FlatBatchResult { LastMeanFraction = 0.5 })
            .Should().Be(Core.Acquisition.SkyBrightnessVerdict.TooDim);
        SkyFlatSessionRunner.Classify(CampaignMode.Morning, Filter("L", 1, 1, 1), null)
            .Should().Be(Core.Acquisition.SkyBrightnessVerdict.TooBright);
    }

    [Fact]
    public void Retry_delay_is_bounded_and_grows_with_distance()
    {
        var request = new SkyFlatSessionRequest { MinProbeWaitSeconds = 5, MaxProbeWaitSeconds = 120 };
        var filter = Filter("L", 1, 1, 1);
        var near = SkyFlatSessionRunner.RetryDelay(request, filter, Core.Acquisition.SkyBrightnessVerdict.TooBright, new FlatBatchResult { LastMeanFraction = 0.6 });
        var far = SkyFlatSessionRunner.RetryDelay(request, filter, Core.Acquisition.SkyBrightnessVerdict.TooBright, new FlatBatchResult { LastMeanFraction = 0.99 });

        near.TotalSeconds.Should().BeGreaterThanOrEqualTo(Core.PluginIdentity.MinimumRetryWaitSeconds);
        far.TotalSeconds.Should().Be(120);
        near.Should().BeLessThan(far);
    }
}
