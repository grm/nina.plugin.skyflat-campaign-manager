namespace SkyFlatCampaignManager.Core.Acquisition;

/// <summary>
/// Robust ADU statistics over a central ROI of a 16-bit-container pixel buffer. Uses a value
/// histogram (O(n), constant memory) so it can run on every flat of a large sensor before save.
/// </summary>
public static class RobustImageStatisticsCalculator
{
    /// <param name="bitDepth">
    /// Effective bit depth of the captured image (NINA <c>ImageProperties.BitDepth</c>). Full scale is
    /// 2^bitDepth − 1. Values outside 1..16 are rejected as corrupted: the full scale is never guessed.
    /// </param>
    public static ImageStatisticsResult Compute(
        ReadOnlySpan<ushort> pixels,
        int width,
        int height,
        double roiFraction,
        int bitDepth)
    {
        if (bitDepth is < 1 or > 16)
        {
            return Corrupted($"Unknown image bit depth ({bitDepth}).");
        }

        if (width <= 0 || height <= 0 || pixels.Length < (long)width * height)
        {
            return Corrupted("Invalid image dimensions or buffer.");
        }

        var maxAdu = (1 << bitDepth) - 1;
        roiFraction = Math.Clamp(roiFraction, 0.1, 1.0);
        var roiWidth = Math.Max(1, (int)(width * roiFraction));
        var roiHeight = Math.Max(1, (int)(height * roiFraction));
        var x0 = (width - roiWidth) / 2;
        var y0 = (height - roiHeight) / 2;

        var histogram = new long[ushort.MaxValue + 1];
        long saturated = 0;
        double sum = 0;
        double sumSq = 0;

        for (var y = y0; y < y0 + roiHeight; y++)
        {
            var row = pixels.Slice(y * width + x0, roiWidth);
            foreach (var v in row)
            {
                histogram[v]++;
                sum += v;
                sumSq += (double)v * v;
                if (v >= maxAdu) saturated++;
            }
        }

        long n = (long)roiWidth * roiHeight;
        var lowerMiddle = ValueAtRank(histogram, (n - 1) / 2);
        var upperMiddle = ValueAtRank(histogram, n / 2);
        var mean = sum / n;
        var variance = Math.Max(0, sumSq / n - mean * mean);

        return new ImageStatisticsResult
        {
            MedianAdu = (lowerMiddle + upperMiddle) / 2.0,
            MeanAdu = mean,
            LowPercentileAdu = ValueAtRank(histogram, (long)(n * 0.1)),
            HighPercentileAdu = ValueAtRank(histogram, Math.Min(n - 1, (long)(n * 0.9))),
            StdDevAdu = Math.Sqrt(variance),
            SaturatedFraction = saturated / (double)n,
            SamplePixelCount = (int)Math.Min(int.MaxValue, n),
            MaxAdu = maxAdu
        };
    }

    /// <summary>Value of the element at zero-based <paramref name="rank"/> in sorted order.</summary>
    private static int ValueAtRank(long[] histogram, long rank)
    {
        long seen = 0;
        for (var value = 0; value < histogram.Length; value++)
        {
            seen += histogram[value];
            if (seen > rank) return value;
        }

        return histogram.Length - 1;
    }

    private static ImageStatisticsResult Corrupted(string reason) => new()
    {
        IsCorrupted = true,
        CorruptionReason = reason
    };
}
