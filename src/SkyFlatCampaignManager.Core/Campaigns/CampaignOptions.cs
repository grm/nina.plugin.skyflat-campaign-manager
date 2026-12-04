namespace SkyFlatCampaignManager.Core.Campaigns;

public sealed class CampaignOptions
{
    public bool PluginEnabled { get; set; } = true;
    public string CampaignName { get; set; } = "Default";
    public string StateDirectory { get; set; } = string.Empty;
    public int ValidityDays { get; set; } = PluginIdentity.DefaultCampaignValidityDays;
    public bool AutoStartExpiredCampaign { get; set; } = true;
    public bool DetailedLogging { get; set; } = true;

    /// <summary>Central fraction of the image used for the median and saturation checks.</summary>
    public double RoiFraction { get; set; } = PluginIdentity.DefaultRoiFraction;

    public double MaxSaturationFraction { get; set; } = PluginIdentity.DefaultMaxSaturationFraction;

    /// <summary>Consecutive SFCM quality rejections after which a filter is parked for the rest of the session.</summary>
    public int MaxRejectedAttemptsPerFilter { get; set; } = PluginIdentity.DefaultMaxRejectedAttemptsPerFilter;

    public double SunSafetySeparationDegrees { get; set; } = PluginIdentity.DefaultSunSafetySeparationDegrees;
    public AstronomicalWindowOptions EveningWindow { get; set; } = AstronomicalWindowOptions.CreateEveningDefaults();
    public AstronomicalWindowOptions MorningWindow { get; set; } = AstronomicalWindowOptions.CreateMorningDefaults();
}

/// <summary>Solar-altitude window for sky-flat acquisition.</summary>
public sealed class AstronomicalWindowOptions
{
    /// <summary>Lowest sun altitude accepted from the options page. Below −18° is astronomical night.</summary>
    public const double LowestAllowedAltitude = -20;

    /// <summary>Highest sun altitude accepted from the options page (pointing is still guarded by the sun-separation limit).</summary>
    public const double HighestAllowedAltitude = 10;

    public double MinSunAltitudeDegrees { get; set; } = -12;
    public double MaxSunAltitudeDegrees { get; set; } = -1;

    public static double ClampAltitude(double degrees)
        => double.IsFinite(degrees) ? Math.Clamp(degrees, LowestAllowedAltitude, HighestAllowedAltitude) : -12;

    /// <summary>
    /// Window from user-entered bounds: each bound clamped to [<see cref="LowestAllowedAltitude"/>,
    /// <see cref="HighestAllowedAltitude"/>], and a reversed pair swapped so the window can still open.
    /// </summary>
    public static AstronomicalWindowOptions Create(double minSunAltitudeDegrees, double maxSunAltitudeDegrees)
    {
        var a = ClampAltitude(minSunAltitudeDegrees);
        var b = ClampAltitude(maxSunAltitudeDegrees);
        return new AstronomicalWindowOptions
        {
            MinSunAltitudeDegrees = Math.Min(a, b),
            MaxSunAltitudeDegrees = Math.Max(a, b)
        };
    }

    public static AstronomicalWindowOptions CreateEveningDefaults() => new()
    {
        MinSunAltitudeDegrees = -12,
        MaxSunAltitudeDegrees = -1
    };

    public static AstronomicalWindowOptions CreateMorningDefaults() => new()
    {
        MinSunAltitudeDegrees = -12,
        MaxSunAltitudeDegrees = -1
    };
}
