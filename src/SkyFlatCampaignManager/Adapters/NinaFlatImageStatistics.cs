using NINA.Image.Interfaces;
using SkyFlatCampaignManager.Core.Acquisition;

namespace NINA.Plugin.SkyFlatCampaignManager.Adapters;

/// <summary>
/// SFCM acceptance statistics from a NINA image: central-ROI median and saturated fraction from the
/// raw buffer (<c>IImageData.Data.FlatArray</c>), full scale from the image's own bit depth
/// (<c>IImageData.Properties.BitDepth</c>). No full-scale value is assumed.
/// </summary>
internal static class NinaFlatImageStatistics
{
    public static ImageStatisticsResult Compute(IImageData imageData, double roiFraction)
    {
        var pixels = imageData.Data?.FlatArray;
        if (pixels is null || pixels.Length == 0)
        {
            return new ImageStatisticsResult { IsCorrupted = true, CorruptionReason = "Pixel data unavailable." };
        }

        var properties = imageData.Properties;
        return RobustImageStatisticsCalculator.Compute(pixels, properties.Width, properties.Height, roiFraction, properties.BitDepth);
    }
}
