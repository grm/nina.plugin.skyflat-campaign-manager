using FluentAssertions;
using SkyFlatCampaignManager.Core;
using SkyFlatCampaignManager.Core.Acquisition;
using SkyFlatCampaignManager.Core.Astronomy;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Equipment;
using SkyFlatCampaignManager.Core.Filters;
using Xunit;

namespace SkyFlatCampaignManager.UnitTests;

public class FilterOrderingTests
{
    private static FilterCampaignSettings F(string name, int eve, int morn, int prio = 100) => new()
    {
        FilterName = name, Enabled = true, TargetCount = 5,
        ManualEveningOrder = eve, ManualMorningOrder = morn, Priority = prio,
        MinExposureSeconds = 0.5, MaxExposureSeconds = 30
    };

    private static CampaignState Campaign(params (string Name, double? Exposure, double? Sun)[] history)
    {
        var state = new CampaignState { Status = CampaignStatus.InProgress };
        foreach (var (name, exposure, sun) in history)
            state.Filters[name] = new FilterProgress { FilterName = name, Target = 5, LastExposureSeconds = exposure, LastSunAltitudeDegrees = sun };
        return state;
    }

    private static readonly IReadOnlyList<FilterCampaignSettings> Wheel = new[] { F("L", 3, 1, 2), F("R", 1, 3, 3), F("Ha", 2, 2, 1) };

    [Fact]
    public void Manual_uses_the_evening_or_morning_column()
    {
        var campaign = Campaign(("L", 0.6, -3), ("R", 2, -4), ("Ha", 25, -5));
        FilterOrdering.Order(FilterOrderStrategyKind.Manual, Wheel, campaign, CampaignMode.Evening, -6)
            .Select(f => f.FilterName).Should().Equal("R", "Ha", "L");
        FilterOrdering.Order(FilterOrderStrategyKind.Manual, Wheel, campaign, CampaignMode.Morning, -6)
            .Select(f => f.FilterName).Should().Equal("L", "Ha", "R");
    }

    [Fact]
    public void Manual_ignores_exposure_history_and_ties_keep_wheel_order()
    {
        var ties = new[] { F("B", 1, 1), F("A", 1, 1), F("C", 0, 0) };
        FilterOrdering.Order(FilterOrderStrategyKind.Manual, ties, Campaign(("A", 0.6, null), ("B", 29, null)), CampaignMode.Evening, -6)
            .Select(f => f.FilterName).Should().Equal("C", "B", "A");
    }

    [Fact]
    public void Only_manual_and_priority_are_strict()
    {
        FilterOrdering.IsStrict(FilterOrderStrategyKind.Manual).Should().BeTrue();
        FilterOrdering.IsStrict(FilterOrderStrategyKind.UserPriority).Should().BeTrue();
        FilterOrdering.IsStrict(FilterOrderStrategyKind.Adaptive).Should().BeFalse();
        FilterOrderStrategyDescriptions.Describe(FilterOrderStrategyKind.Manual).Should().Contain("Never replaced by Adaptive");
    }

    [Fact]
    public void Priority_uses_the_priority_column()
        => FilterOrdering.Order(FilterOrderStrategyKind.UserPriority, Wheel, Campaign(), CampaignMode.Evening, -6)
            .Select(f => f.FilterName).Should().Equal("Ha", "L", "R");

    [Fact]
    public void Adaptive_prefers_the_filter_closest_to_its_limit_and_puts_unknown_filters_last()
    {
        var campaign = Campaign(("L", 1, null), ("Ha", 20, null));
        // Evening: Ha (20 s of 30 s max) is closer to the max than L.
        FilterOrdering.Order(FilterOrderStrategyKind.Adaptive, Wheel, campaign, CampaignMode.Evening, -6)
            .Select(f => f.FilterName).Should().Equal("Ha", "L", "R");
        // Morning: L (1 s, min 0.5 s) is closer to the min.
        FilterOrdering.Order(FilterOrderStrategyKind.Adaptive, Wheel, campaign, CampaignMode.Morning, -6)
            .Select(f => f.FilterName).Should().Equal("L", "Ha", "R");
    }

    [Fact]
    public void Recommended_is_longest_at_dusk_and_shortest_at_dawn()
    {
        var campaign = Campaign(("L", 1, null), ("R", 3, null), ("Ha", 20, null));
        FilterOrdering.Order(FilterOrderStrategyKind.RecommendedMorningEvening, Wheel, campaign, CampaignMode.Evening, -6)
            .Select(f => f.FilterName).Should().Equal("Ha", "R", "L");
        FilterOrdering.Order(FilterOrderStrategyKind.RecommendedMorningEvening, Wheel, campaign, CampaignMode.Morning, -6)
            .Select(f => f.FilterName).Should().Equal("L", "R", "Ha");
    }

    [Fact]
    public void Closest_to_optimal_window_uses_the_last_validated_sun_altitude()
        => FilterOrdering.Order(FilterOrderStrategyKind.ClosestToOptimalWindow, Wheel, Campaign(("L", 1, -9), ("Ha", 9, -4)), CampaignMode.Evening, -5)
            .Select(f => f.FilterName).Should().Equal("Ha", "L", "R");
}

public class FlatValidationTests
{
    private static FlatValidationRequest Request(double target = 0.5, double tol = 0.1) => new()
    {
        TargetHistogramFraction = target, TargetToleranceFraction = tol,
        ExpectedFilterName = "L", ActualFilterName = "L"
    };

    [Theory]
    [InlineData(12, 4095)]
    [InlineData(14, 16383)]
    [InlineData(16, 65535)]
    public void Median_and_saturation_use_the_image_bit_depth(int bitDepth, int fullScale)
    {
        var pixels = new ushort[100 * 100];
        Array.Fill(pixels, (ushort)(fullScale / 2));
        for (var i = 0; i < 50; i++) pixels[50 * 100 + i] = (ushort)fullScale; // saturated row segment inside the ROI
        var stats = RobustImageStatisticsCalculator.Compute(pixels, 100, 100, 1.0, bitDepth);

        stats.MaxAdu.Should().Be(fullScale);
        stats.MedianFraction.Should().BeApproximately(0.5, 0.001);
        stats.SaturatedFraction.Should().BeApproximately(50 / 10000.0, 1e-9);
    }

    [Fact]
    public void Median_is_exact_for_even_and_odd_counts_and_ignores_outliers()
    {
        var odd = new ushort[] { 10, 1000, 20, 30, 65535 };
        RobustImageStatisticsCalculator.Compute(odd, 5, 1, 1.0, 16).MedianAdu.Should().Be(30);
        var even = new ushort[] { 10, 20, 30, 40 };
        RobustImageStatisticsCalculator.Compute(even, 4, 1, 1.0, 16).MedianAdu.Should().Be(25);
    }

    [Fact]
    public void Roi_excludes_the_borders()
    {
        var pixels = new ushort[10 * 10];
        Array.Fill(pixels, (ushort)60000);
        for (var y = 2; y < 8; y++) for (var x = 2; x < 8; x++) pixels[y * 10 + x] = 30000;
        var stats = RobustImageStatisticsCalculator.Compute(pixels, 10, 10, 0.6, 16);
        stats.MedianAdu.Should().Be(30000);
        stats.SamplePixelCount.Should().Be(36);
    }

    [Fact]
    public void Validator_accepts_on_median_within_tolerance_of_target()
    {
        FlatFrameValidator.Validate(FakeSkyFlatExecutor.Stats(0.54), Request()).IsAccepted.Should().BeTrue();
        FlatFrameValidator.Validate(FakeSkyFlatExecutor.Stats(0.56), Request()).IsAccepted.Should().BeFalse();
        FlatFrameValidator.Validate(FakeSkyFlatExecutor.Stats(0.44), Request()).IsAccepted.Should().BeFalse();
    }

    [Fact]
    public void Validator_rejects_saturation_filter_gain_and_offset_mismatches()
    {
        FlatFrameValidator.Validate(FakeSkyFlatExecutor.Stats(0.5, saturated: 0.02), Request()).Reason.Should().Contain("Saturation");
        FlatFrameValidator.Validate(FakeSkyFlatExecutor.Stats(0.5), new FlatValidationRequest
        {
            TargetHistogramFraction = 0.5, TargetToleranceFraction = 0.1,
            ExpectedFilterName = "L", ActualFilterName = "R"
        }).Reason.Should().Contain("Filter mismatch");
        FlatFrameValidator.Validate(FakeSkyFlatExecutor.Stats(0.5), new FlatValidationRequest
        {
            TargetHistogramFraction = 0.5, TargetToleranceFraction = 0.1,
            ExpectedFilterName = "L", ActualFilterName = "L", ExpectedGain = 100, ActualGain = 0
        }).Reason.Should().Contain("Gain mismatch");
        FlatFrameValidator.Validate(FakeSkyFlatExecutor.Stats(0.5), new FlatValidationRequest
        {
            TargetHistogramFraction = 0.5, TargetToleranceFraction = 0.1,
            ExpectedFilterName = "L", ActualFilterName = "L", ExpectedOffset = 10, ActualOffset = 20
        }).Reason.Should().Contain("Offset mismatch");
    }

    [Theory]
    [InlineData(CampaignMode.Evening, SkyBrightnessVerdict.TooBright, true)]
    [InlineData(CampaignMode.Evening, SkyBrightnessVerdict.TooDim, false)]
    [InlineData(CampaignMode.Morning, SkyBrightnessVerdict.TooDim, true)]
    [InlineData(CampaignMode.Morning, SkyBrightnessVerdict.TooBright, false)]
    public void Waiting_only_helps_in_the_direction_twilight_is_moving(CampaignMode mode, SkyBrightnessVerdict verdict, bool expected)
        => TwilightSkyRules.CanImproveByWaiting(mode, verdict).Should().Be(expected);

    [Fact]
    public void Sun_proximity_check()
    {
        new AstronomicalWindowService().IsSunTooClose(10, 30).Should().BeTrue();
        new AstronomicalWindowService().IsSunTooClose(40, 30).Should().BeFalse();
    }
}

public class SavedFlatLedgerTests
{
    private static (CampaignService Service, MemoryFileSystem Fs, TestClock Clock) Create()
    {
        var fs = new MemoryFileSystem();
        var clock = new TestClock();
        return (new CampaignService(new JsonCampaignRepository(fs, "/state"), clock), fs, clock);
    }

    private static readonly FilterCampaignSettings[] Filters = { new() { FilterName = "L", TargetCount = 2, Enabled = true } };

    [Fact]
    public async Task Same_file_confirmed_twice_is_counted_once()
    {
        var (svc, _, _) = Create();
        await svc.GetOrCreateAsync("k", "p", Filters, new CampaignOptions());
        var record = new SavedFlatRecord { Path = "/flats/L_0001.fits", FilterName = "L" };

        (await svc.RecordSavedFlatAsync("k", record)).Counted.Should().BeTrue();
        var again = await svc.RecordSavedFlatAsync("k", new SavedFlatRecord { Path = "/FLATS/l_0001.fits", FilterName = "L" });

        again.Duplicate.Should().BeTrue();
        again.Campaign!.Filters["L"].Accepted.Should().Be(1);
        again.Campaign.SavedFlats.Should().ContainSingle();
    }

    [Fact]
    public async Task Surplus_file_is_recorded_but_not_counted()
    {
        var (svc, _, _) = Create();
        await svc.GetOrCreateAsync("k", "p", Filters, new CampaignOptions());
        for (var i = 0; i < 3; i++)
            await svc.RecordSavedFlatAsync("k", new SavedFlatRecord { Path = $"/f/{i}.fits", FilterName = "L" });

        var state = (await svc.EvaluateRequirementAsync("k", new CampaignOptions())).Campaign!;
        state.Filters["L"].Accepted.Should().Be(2);
        state.SavedFlats.Count(f => f.CountedTowardTarget).Should().Be(2);
        state.SavedFlats.Count(f => !f.CountedTowardTarget).Should().Be(1);
    }

    [Fact]
    public async Task Late_confirmation_after_invalidation_does_not_revive_counts()
    {
        var (svc, _, _) = Create();
        await svc.GetOrCreateAsync("k", "p", Filters, new CampaignOptions());
        await svc.InvalidateAsync("k", "optics changed");
        var outcome = await svc.RecordSavedFlatAsync("k", new SavedFlatRecord { Path = "/f/late.fits", FilterName = "L" });

        outcome.Counted.Should().BeFalse();
        outcome.Campaign!.Status.Should().Be(CampaignStatus.Invalidated);
    }

    [Fact]
    public async Task Reset_filter_clears_its_count_and_ledger_entries()
    {
        var (svc, _, _) = Create();
        await svc.GetOrCreateAsync("k", "p", Filters, new CampaignOptions());
        await svc.RecordSavedFlatAsync("k", new SavedFlatRecord { Path = "/f/1.fits", FilterName = "L" });
        var state = await svc.ResetFilterAsync("k", "L");
        state.Filters["L"].Accepted.Should().Be(0);
        state.SavedFlats.Should().BeEmpty();
    }

    [Fact]
    public async Task Tracker_counts_only_after_confirmation_and_ignores_unknown_or_repeated_keys()
    {
        var (svc, _, clock) = Create();
        await svc.GetOrCreateAsync("k", "p", Filters, new CampaignOptions());
        var tracker = new FlatFrameTracker(svc, "k", new CampaignOptions(), new ApproximateSunAltitudeProvider(overrideCalc: _ => -5), clock);
        using var cts = new CancellationTokenSource();
        var gate = tracker.BeginBatch(Filters[0], 2, CampaignMode.Evening, cts);
        var key = new object();

        (await gate.EvaluateAsync(key, new FlatFrameObservation { Statistics = FakeSkyFlatExecutor.Stats(0.5), FilterName = "L" })).Save.Should().BeTrue();
        tracker.PendingCount.Should().Be(1);
        (await svc.EvaluateRequirementAsync("k", new CampaignOptions())).Campaign!.Filters["L"].Accepted.Should().Be(0, "forwarded is not saved");

        await tracker.ConfirmSavedAsync(new object(), "/f/other.fits");
        await tracker.ConfirmSavedAsync(key, "/f/1.fits");
        await tracker.ConfirmSavedAsync(key, "/f/1.fits");

        tracker.PendingCount.Should().Be(0);
        tracker.CountedThisSession.Should().Be(1);
        var state = (await svc.EvaluateRequirementAsync("k", new CampaignOptions())).Campaign!;
        state.Filters["L"].Accepted.Should().Be(1);
        state.SavedFlats.Single().SunAltitudeDegrees.Should().Be(-5);
    }
}

public class CampaignMigrationTests
{
    private static readonly string CampaignFile = Path.Combine("/state", "default.campaign.json");

    // Written by SFCM 0.0.11 (schema 1): string enums, camelCase, no ledger.
    private const string SchemaOneCampaign = """
    {
      "schemaVersion": 1,
      "campaignId": "2026-09-20-default",
      "profileId": "p1",
      "campaignName": "Default",
      "createdAtUtc": "2026-09-20T18:00:00Z",
      "status": "inProgress",
      "filters": {
        "L": { "filterName": "L", "target": 30, "minimumAcceptableCount": 18, "accepted": 12, "rejected": 4, "lastExposureSeconds": 1.2, "lastMeasuredAdu": 32000, "lastSunAltitudeDegrees": -5.5, "exposureRatioToReference": 1.0 },
        "Ha": { "filterName": "Ha", "target": 30, "minimumAcceptableCount": 18, "accepted": 30, "rejected": 0 }
      }
    }
    """;

    [Fact]
    public async Task Schema_one_campaign_migrates_without_losing_progress()
    {
        var fs = new MemoryFileSystem();
        fs.WriteAllText(CampaignFile, SchemaOneCampaign);
        var repo = new JsonCampaignRepository(fs, "/state");

        var loaded = await repo.LoadAsync("default");

        loaded!.SchemaVersion.Should().Be(PluginIdentity.CurrentSchemaVersion);
        loaded.CampaignKey.Should().Be("default");
        loaded.Status.Should().Be(CampaignStatus.InProgress);
        loaded.Filters["l"].Accepted.Should().Be(12, "filter lookups stay case-insensitive after load");
        loaded.Filters["L"].Rejected.Should().Be(4);
        loaded.Filters["L"].LastSunAltitudeDegrees.Should().Be(-5.5);
        loaded.Filters["Ha"].IsComplete.Should().BeTrue();
        loaded.SavedFlats.Should().BeEmpty();
    }

    [Fact]
    public async Task Migrated_campaign_resumes_and_is_saved_as_schema_two()
    {
        var fs = new MemoryFileSystem();
        fs.WriteAllText(CampaignFile, SchemaOneCampaign);
        var svc = new CampaignService(new JsonCampaignRepository(fs, "/state"), new TestClock());
        var filters = new[]
        {
            new FilterCampaignSettings { FilterName = "L", TargetCount = 30, MinimumAcceptableCount = 18 },
            new FilterCampaignSettings { FilterName = "Ha", TargetCount = 30, MinimumAcceptableCount = 18 }
        };

        var resumed = await svc.GetOrCreateAsync("default", "p1", filters, new CampaignOptions());
        resumed.CampaignId.Should().Be("2026-09-20-default", "an incomplete campaign is resumed, not recreated");
        await svc.AcceptFlatAsync("default", "L", 1.1, 32100);

        var json = fs.ReadAllText(CampaignFile);
        json.Should().Contain("\"schemaVersion\": 2").And.Contain("savedFlats");
        var reloaded = await new JsonCampaignRepository(fs, "/state").LoadAsync("default");
        reloaded!.Filters["L"].Accepted.Should().Be(13);
        reloaded.Filters["Ha"].Accepted.Should().Be(30);
    }

    [Fact]
    public void Newer_schema_is_refused_rather_than_misread()
    {
        var act = () => CampaignSchemaMigrator.Migrate(new CampaignState { SchemaVersion = PluginIdentity.CurrentSchemaVersion + 1 }, "k");
        act.Should().Throw<InvalidOperationException>();
    }
}

public class CampaignProgressReportTests
{
    private static readonly FilterCampaignSettings[] Config =
    {
        new() { FilterName = "L", TargetCount = 10, MinimumAcceptableCount = 6, Enabled = true },
        new() { FilterName = "Ha", TargetCount = 8, MinimumAcceptableCount = 4, Enabled = true },
        new() { FilterName = "OIII", TargetCount = 8, MinimumAcceptableCount = 4, Enabled = false }
    };

    [Fact]
    public void Rows_show_validated_target_minimum_and_remaining()
    {
        var state = new CampaignState { Status = CampaignStatus.InProgress };
        state.Filters["L"] = new FilterProgress { FilterName = "L", Target = 10, MinimumAcceptableCount = 6, Accepted = 7, Rejected = 2 };
        state.Filters["Ha"] = new FilterProgress { FilterName = "Ha", Target = 8, MinimumAcceptableCount = 4, Accepted = 8 };

        var rows = CampaignProgressReport.Build(new CampaignRequirement { IsRequired = true, IsIncomplete = true, Campaign = state }, Config);

        rows.Select(r => (r.FilterName, r.Validated, r.Target, r.Minimum, r.Remaining, r.Status)).Should().Equal(
            ("L", 7, 10, 6, 3, "Minimum reached"),
            ("Ha", 8, 8, 4, 0, "Complete"),
            ("OIII", 0, 0, 0, 0, "Disabled"));
        rows[0].Rejected.Should().Be(2);
    }

    [Fact]
    public void Expired_campaign_is_shown_as_restarting()
    {
        var state = new CampaignState { Status = CampaignStatus.Completed };
        state.Filters["L"] = new FilterProgress { FilterName = "L", Target = 10, Accepted = 10 };

        var rows = CampaignProgressReport.Build(new CampaignRequirement { IsRequired = true, IsExpired = true, Campaign = state }, Config);

        rows[0].Validated.Should().Be(0);
        rows[0].Remaining.Should().Be(10);
        rows[0].Status.Should().Be("Expired — restarts");
    }
}

public class WindowOptionsTests
{
    [Fact]
    public void Reversed_bounds_are_swapped_and_extremes_clamped()
    {
        var w = AstronomicalWindowOptions.Create(-1, -12);
        w.MinSunAltitudeDegrees.Should().Be(-12);
        w.MaxSunAltitudeDegrees.Should().Be(-1);

        var clamped = AstronomicalWindowOptions.Create(-45, 30);
        clamped.MinSunAltitudeDegrees.Should().Be(AstronomicalWindowOptions.LowestAllowedAltitude);
        clamped.MaxSunAltitudeDegrees.Should().Be(AstronomicalWindowOptions.HighestAllowedAltitude);

        AstronomicalWindowOptions.ClampAltitude(double.NaN).Should().Be(-12);
    }

    [Theory]
    [InlineData(-2, AstronomicalWindowState.TooEarly)]
    [InlineData(-5, AstronomicalWindowState.Open)]
    [InlineData(-9, AstronomicalWindowState.TooLate)]
    public void Custom_evening_window_is_honoured(double sun, AstronomicalWindowState expected)
        => new AstronomicalWindowService().Evaluate(CampaignMode.Evening, sun, AstronomicalWindowOptions.Create(-8, -3))
            .Should().Be(expected);
}

public class SkyPreCheckTests
{
    private static readonly FilterCampaignSettings F = new()
    {
        FilterName = "L", TargetHistogramFraction = 0.5, TargetToleranceFraction = 0.1,
        MinExposureSeconds = 0.5, MaxExposureSeconds = 30
    };

    [Fact]
    public void Brighter_than_tolerance_at_minimum_is_too_bright()
        => SkyPreCheck.Evaluate(F, 0.5, 0.6, 0).Outcome.Should().Be(PreCheckOutcome.TooBright);

    [Fact]
    public void Within_tolerance_is_feasible()
        => SkyPreCheck.Evaluate(F, 0.5, 0.5, 0).Outcome.Should().Be(PreCheckOutcome.Feasible);

    [Fact]
    public void Dim_frame_whose_underestimate_exceeds_max_is_too_dim()
        => SkyPreCheck.Evaluate(F, 0.5, 0.005, 0).Outcome.Should().Be(PreCheckOutcome.TooDim); // needs ≥ 50 s > 30 s

    [Fact]
    public void Dim_frame_within_reach_asks_for_a_confirming_probe_then_leaves_it_to_nina()
    {
        var first = SkyPreCheck.Evaluate(F, 0.5, 0.1, 0);
        first.Outcome.Should().Be(PreCheckOutcome.NeedProbe);
        first.NextExposureSeconds.Should().BeApproximately(2.5, 1e-9);
        SkyPreCheck.Evaluate(F, 2.5, 0.3, 1).Outcome.Should().Be(PreCheckOutcome.Feasible);
    }

    [Fact]
    public void Dim_at_maximum_is_too_dim_and_black_frames_check_the_maximum()
    {
        SkyPreCheck.Evaluate(F, 30, 0.2, 1).Outcome.Should().Be(PreCheckOutcome.TooDim);
        var black = SkyPreCheck.Evaluate(F, 0.5, 0, 0);
        black.Outcome.Should().Be(PreCheckOutcome.NeedProbe);
        black.NextExposureSeconds.Should().Be(30);
    }

    [Fact]
    public void Level_that_does_not_rise_with_exposure_is_too_dim()
    {
        // NINA camera simulator (Random mode): constant 7.6 % whatever the exposure.
        var first = SkyPreCheck.Evaluate(F, 0.5, 0.076, 0);
        first.Outcome.Should().Be(PreCheckOutcome.NeedProbe);
        SkyPreCheck.Evaluate(F, first.NextExposureSeconds!.Value, 0.076, 1, (0.5, 0.076)).Outcome.Should().Be(PreCheckOutcome.TooDim);
    }

    [Fact]
    public void Two_probe_prediction_is_used_with_a_margin_and_bias_does_not_cause_false_rejection()
    {
        // Bias 1.5 %: 5 % at 0.5 s, 36.5 % at 5 s → 45 % reached at ~6.2 s: feasible.
        SkyPreCheck.Evaluate(F, 5, 0.365, 1, (0.5, 0.05)).Outcome.Should().Be(PreCheckOutcome.Feasible);
        // 2 % at 0.5 s, 4 % at 20 s → lower bound at ~430 s ≫ 1.5 × 30 s.
        SkyPreCheck.Evaluate(F, 20, 0.04, 1, (0.5, 0.02)).Outcome.Should().Be(PreCheckOutcome.TooDim);
        // 10.5 % at 0.5 s, 20 % at 10 s → slope 1 %/s → 45 % at 35 s: beyond 30 s but inside the 1.5× margin → left to NINA.
        SkyPreCheck.Evaluate(F, 10, 0.20, 1, (0.5, 0.105)).Outcome.Should().Be(PreCheckOutcome.Feasible);
        // Same probes with a smaller slope (0.5 %/s → 60 s) → beyond the margin → too dim.
        SkyPreCheck.Evaluate(F, 10, 0.20, 1, (0.5, 0.1525)).Outcome.Should().Be(PreCheckOutcome.TooDim);
    }

    [Fact]
    public void Bright_second_probe_after_a_dim_first_is_feasible()
        => SkyPreCheck.Evaluate(F, 5, 0.95, 1).Outcome.Should().Be(PreCheckOutcome.Feasible);
}
