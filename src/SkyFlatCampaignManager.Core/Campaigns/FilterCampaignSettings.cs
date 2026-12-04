namespace SkyFlatCampaignManager.Core.Campaigns;

public sealed class FilterCampaignSettings
{
    public string FilterName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>Desired number of validated flats.</summary>
    public int TargetCount { get; set; } = 30;

    /// <summary>Lower usability threshold. Informational: only <see cref="TargetCount"/> completes a filter.</summary>
    public int MinimumAcceptableCount { get; set; } = 20;

    /// <summary>Normalized target histogram level, 0.0–1.0 of full scale. Passed to NINA as <c>HistogramTargetPercentage</c>.</summary>
    public double TargetHistogramFraction { get; set; } = PluginIdentity.DefaultTargetHistogramFraction;

    /// <summary>NINA-style tolerance as a fraction OF THE TARGET. Passed to NINA as <c>HistogramTolerancePercentage</c>.</summary>
    public double TargetToleranceFraction { get; set; } = PluginIdentity.DefaultTargetToleranceFraction;

    /// <summary>Legacy raw-ADU target. Read only to migrate schema-1 filter configuration; never written.</summary>
    public double? TargetAdu { get; set; }

    /// <summary>Legacy raw-ADU tolerance. Read only to migrate schema-1 filter configuration; never written.</summary>
    public double? AduTolerance { get; set; }

    public double MinExposureSeconds { get; set; } = PluginIdentity.DefaultMinExposureSeconds;
    public double MaxExposureSeconds { get; set; } = PluginIdentity.DefaultMaxExposureSeconds;

    /// <summary>-1 = camera default (same convention as NINA's TakeExposure).</summary>
    public int Gain { get; set; } = -1;

    /// <summary>-1 = camera default (same convention as NINA's TakeExposure).</summary>
    public int Offset { get; set; } = -1;

    public int BinningX { get; set; } = 1;
    public int BinningY { get; set; } = 1;

    /// <summary>Camera readout-mode index for flats. Null leaves the camera's normal-image readout mode unchanged.</summary>
    public int? ReadoutMode { get; set; }

    public int ManualEveningOrder { get; set; } = 100;
    public int ManualMorningOrder { get; set; } = 100;
    public int Priority { get; set; } = 100;
}
