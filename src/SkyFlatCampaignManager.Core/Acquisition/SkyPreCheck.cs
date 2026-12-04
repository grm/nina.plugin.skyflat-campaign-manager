using SkyFlatCampaignManager.Core.Campaigns;

namespace SkyFlatCampaignManager.Core.Acquisition;

public enum PreCheckOutcome
{
    /// <summary>Some exposure inside [Min, Max] can plausibly reach the target: run NINA's Sky Flats.</summary>
    Feasible,

    /// <summary>Certain: even the minimum exposure is brighter than the tolerance.</summary>
    TooBright,

    /// <summary>Certain: even the maximum exposure would stay dimmer than the tolerance.</summary>
    TooDim,

    /// <summary>Inconclusive: take one more probe at <see cref="PreCheckStep.NextExposureSeconds"/>.</summary>
    NeedProbe
}

public sealed record PreCheckStep(PreCheckOutcome Outcome, double? NextExposureSeconds, string Reason);

/// <summary>
/// Cheap, unsaved probe exposures taken by SFCM before starting a NINA Twilight Sky Flats batch, so
/// that a filter the sky cannot serve right now does not cost NINA's full exposure search (up to
/// ~20 frames, possibly near the maximum exposure).
///
/// The first probe is at the filter's minimum exposure; at most <see cref="MaxProbes"/> probes are
/// taken. A verdict is returned only when it is certain under a linear sensor with a positive bias
/// (offset): for a frame dimmer than the target, <c>exposure × target / measured</c> ignores the bias
/// and therefore <b>under</b>-estimates the exposure really needed — if even that exceeds the maximum,
/// no exposure in range can work. For a brighter frame it <b>over</b>-estimates, so "below the
/// minimum" is also certain. Anything else is left to NINA.
/// </summary>
public static class SkyPreCheck
{
    public const int MaxProbes = 2;

    /// <summary>Frames at or above this level are treated as saturated: no usable ratio.</summary>
    public const double SaturatedLevel = 0.9;

    /// <summary>Below this level the frame carries no usable ratio (black / unreadable).</summary>
    public const double BlackLevel = 0.001;

    /// <summary>
    /// Two-probe rule safety margin: the bias-free linear prediction must exceed the maximum by this
    /// factor. It covers twilight changing between the two probes (evening darkening flattens the
    /// measured slope by roughly 10–20 %).
    /// </summary>
    public const double TwoProbeMargin = 1.5;

    public static double FirstExposure(FilterCampaignSettings filter) => filter.MinExposureSeconds;

    /// <param name="probeIndex">0 for the first probe.</param>
    /// <param name="level">Measured level of the probe as a fraction of full scale (SFCM uses the ROI median).</param>
    /// <param name="previous">Previous probe of the same check (exposure, level), if any.</param>
    public static PreCheckStep Evaluate(FilterCampaignSettings filter, double exposureSeconds, double level, int probeIndex,
        (double Exposure, double Level)? previous = null)
    {
        var min = filter.MinExposureSeconds;
        var max = Math.Max(min, filter.MaxExposureSeconds);
        var target = filter.TargetHistogramFraction;
        var lower = target * (1 - filter.TargetToleranceFraction);
        var upper = target * (1 + filter.TargetToleranceFraction);
        var atMin = exposureSeconds <= min * (1 + 1e-9);
        var atMax = exposureSeconds >= max * (1 - 1e-9);
        var lastProbe = probeIndex >= MaxProbes - 1;

        if (level > upper)
        {
            if (atMin)
                return new(PreCheckOutcome.TooBright, null, $"{level:P0} at the minimum exposure {min:0.###}s is above the tolerance");
            if (level < SaturatedLevel && exposureSeconds * target / level < min)
                return new(PreCheckOutcome.TooBright, null, $"needs less than the minimum exposure {min:0.###}s");
            return new(PreCheckOutcome.Feasible, null, "an exposure between the probes reaches the target");
        }

        if (level >= lower)
            return new(PreCheckOutcome.Feasible, null, $"{level:P0} at {exposureSeconds:0.###}s is within the tolerance");

        if (atMax)
            return new(PreCheckOutcome.TooDim, null, $"{level:P0} at the maximum exposure {max:0.###}s is below the tolerance");

        if (level <= BlackLevel)
            return lastProbe
                ? new(PreCheckOutcome.Feasible, null, "probe too dark to extrapolate; left to NINA")
                : new(PreCheckOutcome.NeedProbe, max, "probe too dark to extrapolate; checking the maximum exposure");

        var needed = exposureSeconds * target / level;
        if (needed > max)
            return new(PreCheckOutcome.TooDim, null, $"needs at least {needed:0.#}s, above the maximum {max:0.###}s");

        // Two probes: the slope between them removes the bias. If more exposure did not raise the
        // level, or the bias-free prediction to reach even the LOWER tolerance bound is far beyond
        // the maximum, no exposure in range can work.
        if (previous is { } p && exposureSeconds > p.Exposure * 1.5)
        {
            var slope = (level - p.Level) / (exposureSeconds - p.Exposure);
            if (slope <= 0)
                return new(PreCheckOutcome.TooDim, null,
                    $"level did not rise ({p.Level:P1} at {p.Exposure:0.###}s, {level:P1} at {exposureSeconds:0.###}s); longer exposures will not reach the target");
            var toLowerBound = exposureSeconds + (lower - level) / slope;
            if (toLowerBound > max * TwoProbeMargin)
                return new(PreCheckOutcome.TooDim, null,
                    $"the two probes predict {toLowerBound:0.#}s to reach the tolerance, far above the maximum {max:0.###}s");
        }

        return lastProbe
            ? new(PreCheckOutcome.Feasible, null, $"about {needed:0.##}s needed; left to NINA")
            : new(PreCheckOutcome.NeedProbe, Math.Clamp(needed, min, max), $"about {needed:0.##}s needed; confirming");
    }
}
