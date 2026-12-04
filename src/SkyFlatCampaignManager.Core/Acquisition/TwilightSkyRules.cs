using SkyFlatCampaignManager.Core.Campaigns;

namespace SkyFlatCampaignManager.Core.Acquisition;

/// <summary>Why a native Twilight Sky Flats batch could not continue for a filter.</summary>
public enum SkyBrightnessVerdict
{
    /// <summary>Even the minimum exposure is above the histogram tolerance.</summary>
    TooBright,

    /// <summary>Even the maximum exposure is below the histogram tolerance.</summary>
    TooDim
}

/// <summary>
/// Direction-aware twilight rules.
///
/// EVENING (sky darkening): a filter that is too bright now will become usable — waiting helps.
/// A filter that is already too dim will only get dimmer — it is done for this session.
///
/// MORNING (sky brightening): too dim now will become usable — waiting helps. Too bright will only
/// get brighter — done for this session.
/// </summary>
public static class TwilightSkyRules
{
    public static bool CanImproveByWaiting(CampaignMode mode, SkyBrightnessVerdict verdict) => mode switch
    {
        CampaignMode.Evening => verdict == SkyBrightnessVerdict.TooBright,
        CampaignMode.Morning => verdict == SkyBrightnessVerdict.TooDim,
        _ => false
    };

    /// <summary>
    /// The way twilight pushes a filter out of range during an acquisition run: evening exposures
    /// grow until they exceed the maximum, morning exposures shrink below the minimum. Used when NINA
    /// stops a batch without saying which bound was crossed.
    /// </summary>
    public static SkyBrightnessVerdict DriftDirection(CampaignMode mode)
        => mode == CampaignMode.Morning ? SkyBrightnessVerdict.TooBright : SkyBrightnessVerdict.TooDim;

    public static string Describe(CampaignMode mode, SkyBrightnessVerdict verdict) => (mode, verdict) switch
    {
        (CampaignMode.Evening, SkyBrightnessVerdict.TooBright) => "sky still too bright for this filter; waiting may help",
        (CampaignMode.Evening, SkyBrightnessVerdict.TooDim) => "sky already too dark for this filter; done for this session",
        (CampaignMode.Morning, SkyBrightnessVerdict.TooDim) => "sky still too dark for this filter; waiting may help",
        (CampaignMode.Morning, SkyBrightnessVerdict.TooBright) => "sky already too bright for this filter; done for this session",
        _ => verdict.ToString()
    };
}
