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
    public double MinSunAltitudeDegrees { get; set; } = -12;
    public double MaxSunAltitudeDegrees { get; set; } = -1;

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
