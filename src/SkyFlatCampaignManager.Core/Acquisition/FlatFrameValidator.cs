namespace SkyFlatCampaignManager.Core.Acquisition;

public sealed class FlatValidationRequest
{
    /// <summary>Target histogram level as a fraction of full scale, 0.0–1.0 (e.g. 0.40 = 40%).</summary>
    public double TargetHistogramFraction { get; init; }

    /// <summary>
    /// NINA-style tolerance expressed as a fraction OF THE TARGET (same meaning as NINA's
    /// <c>HistogramTolerancePercentage</c>). 0.40 target with 0.10 tolerance accepts 36%–44%.
    /// </summary>
    public double TargetToleranceFraction { get; init; }

    public double MaxSaturationFraction { get; init; } = PluginIdentity.DefaultMaxSaturationFraction;
    public string ExpectedFilterName { get; init; } = string.Empty;
    public string ActualFilterName { get; init; } = string.Empty;
    public int ExpectedGain { get; init; } = -1;
    public int ActualGain { get; init; } = -1;
    public int ExpectedOffset { get; init; } = -1;
    public int ActualOffset { get; init; } = -1;
}

public sealed class FlatValidationResult
{
    public bool IsAccepted { get; init; }
    public string Reason { get; init; } = string.Empty;

    /// <summary>Measured ROI median ADU. Acceptance uses the median, not the mean.</summary>
    public double MeasuredAdu { get; init; }

    /// <summary>Measured ROI median as a fraction of the image's full scale.</summary>
    public double MeasuredHistogramFraction { get; init; }

    /// <summary>ROI arithmetic mean ADU — diagnostic only (NINA's own check is on the full-frame mean).</summary>
    public double MeasuredMeanAdu { get; init; }

    public double SaturatedFraction { get; init; }

    /// <summary>Target ADU for the image's real bit depth. Diagnostics only.</summary>
    public double TargetAdu { get; init; }

    /// <summary>Tolerance in ADU for the image's real bit depth. Diagnostics only.</summary>
    public double ToleranceAdu { get; init; }
}

/// <summary>
/// SFCM's own acceptance rule, applied to every frame NINA's Twilight Sky Flats wants to save:
/// ROI <b>median</b> inside target ± tolerance, saturated fraction under the limit, and the frame
/// taken with the expected filter/gain/offset. Full scale always comes from the image itself.
/// </summary>
public static class FlatFrameValidator
{
    public static FlatValidationResult Validate(ImageStatisticsResult stats, FlatValidationRequest request)
    {
        var maxAdu = stats.MaxAdu;
        var targetAdu = request.TargetHistogramFraction * maxAdu;
        var toleranceAdu = targetAdu * request.TargetToleranceFraction;

        if (stats.IsCorrupted)
            return Reject(stats, targetAdu, toleranceAdu, stats.CorruptionReason ?? "Corrupted image.");

        if (maxAdu <= 0)
            return Reject(stats, targetAdu, toleranceAdu, "Image full scale (bit depth) is unknown.");

        if (!string.Equals(request.ExpectedFilterName, request.ActualFilterName, StringComparison.OrdinalIgnoreCase))
            return Reject(stats, targetAdu, toleranceAdu, $"Filter mismatch (expected {request.ExpectedFilterName}, got {request.ActualFilterName}).");

        if (request.ExpectedGain >= 0 && request.ActualGain >= 0 && request.ExpectedGain != request.ActualGain)
            return Reject(stats, targetAdu, toleranceAdu, $"Gain mismatch (expected {request.ExpectedGain}, got {request.ActualGain}).");

        if (request.ExpectedOffset >= 0 && request.ActualOffset >= 0 && request.ExpectedOffset != request.ActualOffset)
            return Reject(stats, targetAdu, toleranceAdu, $"Offset mismatch (expected {request.ExpectedOffset}, got {request.ActualOffset}).");

        if (stats.SaturatedFraction > request.MaxSaturationFraction)
            return Reject(stats, targetAdu, toleranceAdu,
                $"Saturation {stats.SaturatedFraction:P2} exceeds limit {request.MaxSaturationFraction:P2}.");

        if (Math.Abs(stats.MedianAdu - targetAdu) > toleranceAdu)
            return Reject(stats, targetAdu, toleranceAdu,
                $"Median histogram level {stats.MedianFraction:P1} / {stats.MedianAdu:F0} ADU outside target " +
                $"{request.TargetHistogramFraction:P1} / {targetAdu:F0} ADU (±{request.TargetToleranceFraction:P0} of target = ±{toleranceAdu:F0} ADU).");

        return Result(true, "Accepted", stats, targetAdu, toleranceAdu);
    }

    private static FlatValidationResult Reject(ImageStatisticsResult stats, double targetAdu, double toleranceAdu, string reason)
        => Result(false, reason, stats, targetAdu, toleranceAdu);

    private static FlatValidationResult Result(bool accepted, string reason, ImageStatisticsResult stats, double targetAdu, double toleranceAdu) => new()
    {
        IsAccepted = accepted,
        Reason = reason,
        MeasuredAdu = stats.MedianAdu,
        MeasuredHistogramFraction = stats.MedianFraction,
        MeasuredMeanAdu = stats.MeanAdu,
        SaturatedFraction = stats.SaturatedFraction,
        TargetAdu = targetAdu,
        ToleranceAdu = toleranceAdu
    };
}
