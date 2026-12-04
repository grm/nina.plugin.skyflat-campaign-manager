using System.ComponentModel.Composition;
using Newtonsoft.Json;
using NINA.Astrometry.Interfaces;
using NINA.Core.Model;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.SkyFlatCampaignManager.Services;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Filters;

namespace NINA.Plugin.SkyFlatCampaignManager.Sequencer.Instructions;

/// <summary>
/// Legacy single-instruction form, kept so existing sequences still load and run. Same engine as the
/// Sky Flat Campaign Container, without lifecycle event hooks.
/// </summary>
[ExportMetadata("Name", "Run Sky Flat Campaign")]
[ExportMetadata("Description", "Runs an evening/morning multi-day sky flat campaign with NINA's Twilight Sky Flats. Only validated, saved flats advance the campaign. SQM optional.")]
[ExportMetadata("Icon", "BrightnessSVG")]
[ExportMetadata("Category", "Sky Flat Campaign Manager")]
[Export(typeof(ISequenceItem))]
[JsonObject(MemberSerialization.OptIn)]
public class RunSkyFlatCampaignInstruction : SequenceItem, ISkyFlatRunSettings
{
    private readonly SkyFlatNinaServices _nina;
    private FilterOrderStrategyKind _strategy;

    [ImportingConstructor]
    public RunSkyFlatCampaignInstruction(IProfileService profileService, ICameraMediator cameraMediator,
        IFilterWheelMediator filterWheelMediator, ITelescopeMediator telescopeMediator,
        IImagingMediator imagingMediator, IImageSaveMediator imageSaveMediator,
        IImageHistoryVM imageHistoryVM, IWeatherDataMediator weatherDataMediator,
        IApplicationStatusMediator applicationStatusMediator, ITwilightCalculator twilightCalculator)
        : this(new SkyFlatNinaServices
        {
            Profile = profileService,
            Camera = cameraMediator,
            FilterWheel = filterWheelMediator,
            Telescope = telescopeMediator,
            Imaging = imagingMediator,
            ImageSave = imageSaveMediator,
            ImageHistory = imageHistoryVM,
            Weather = weatherDataMediator,
            Twilight = twilightCalculator,
            ApplicationStatus = applicationStatusMediator
        })
    {
    }

    private RunSkyFlatCampaignInstruction(SkyFlatNinaServices nina)
    {
        _nina = nina;
        Mode = CampaignMode.Automatic;
        Strategy = FilterOrderStrategyKind.Manual;
        MaxDurationMinutes = 90;
        AllowWaitForSky = true;
        MaxWaitMinutes = 45;
        AdaptiveProbeWait = true;
        MinProbeWaitSeconds = 30;
        MaxProbeWaitSeconds = 120;
        SkipLateEveningStart = true;
        LatestEveningStartSunAltitudeDegrees = -10;
        CampaignKey = "default";
        UseSqm = false;
        PointingMode = MountPointingMode.AltAz;
        Tracking = TrackingMode.DisableTracking;
        TargetAltitudeDegrees = 70;
        TargetAzimuthDegrees = 270;
        SunOffsetDegrees = 40;
        RestorePointingAtEnd = false;
        DitherBetweenFrames = false;
        PreCheckSky = true;
        WhenNoFilterFeasible = WhenNoFilterFeasibleAction.Wait;
        OnFilterError = OnFilterErrorAction.ContinueNextFilter;
    }

    private RunSkyFlatCampaignInstruction(RunSkyFlatCampaignInstruction copyMe) : this(copyMe._nina)
    {
        CopyMetaData(copyMe);
        Mode = copyMe.Mode;
        Strategy = copyMe.Strategy;
        MaxDurationMinutes = copyMe.MaxDurationMinutes;
        AllowWaitForSky = copyMe.AllowWaitForSky;
        MaxWaitMinutes = copyMe.MaxWaitMinutes;
        AdaptiveProbeWait = copyMe.AdaptiveProbeWait;
        MinProbeWaitSeconds = copyMe.MinProbeWaitSeconds;
        MaxProbeWaitSeconds = copyMe.MaxProbeWaitSeconds;
        SkipLateEveningStart = copyMe.SkipLateEveningStart;
        LatestEveningStartSunAltitudeDegrees = copyMe.LatestEveningStartSunAltitudeDegrees;
        CampaignKey = copyMe.CampaignKey;
        UseSqm = copyMe.UseSqm;
        PointingMode = copyMe.PointingMode;
        Tracking = copyMe.Tracking;
        TargetAltitudeDegrees = copyMe.TargetAltitudeDegrees;
        TargetAzimuthDegrees = copyMe.TargetAzimuthDegrees;
        SunOffsetDegrees = copyMe.SunOffsetDegrees;
        RestorePointingAtEnd = copyMe.RestorePointingAtEnd;
        DitherBetweenFrames = copyMe.DitherBetweenFrames;
        PreCheckSky = copyMe.PreCheckSky;
        WhenNoFilterFeasible = copyMe.WhenNoFilterFeasible;
        OnFilterError = copyMe.OnFilterError;
    }

    [JsonProperty] public CampaignMode Mode { get; set; }

    /// <summary>Persisted as "Strategy" for compatibility with existing sequences.</summary>
    [JsonProperty]
    public FilterOrderStrategyKind Strategy
    {
        get => _strategy;
        set
        {
            _strategy = value;
            RaisePropertyChanged(nameof(Strategy));
            RaisePropertyChanged(nameof(StrategyDescription));
        }
    }

    public string StrategyDescription => FilterOrderStrategyDescriptions.Describe(_strategy);
    FilterOrderStrategyKind ISkyFlatRunSettings.FilterStrategy => Strategy;

    [JsonProperty] public double MaxDurationMinutes { get; set; }
    [JsonProperty] public bool AllowWaitForSky { get; set; }
    [JsonProperty] public double MaxWaitMinutes { get; set; }
    [JsonProperty] public bool AdaptiveProbeWait { get; set; }
    [JsonProperty] public double MinProbeWaitSeconds { get; set; }
    [JsonProperty] public double MaxProbeWaitSeconds { get; set; }
    [JsonProperty] public bool SkipLateEveningStart { get; set; }
    [JsonProperty] public double LatestEveningStartSunAltitudeDegrees { get; set; }
    [JsonProperty] public string CampaignKey { get; set; }
    [JsonProperty] public bool UseSqm { get; set; }
    [JsonProperty] public MountPointingMode PointingMode { get; set; }
    [JsonProperty] public TrackingMode Tracking { get; set; }
    [JsonProperty] public double TargetAltitudeDegrees { get; set; }
    [JsonProperty] public double TargetAzimuthDegrees { get; set; }
    [JsonProperty] public double SunOffsetDegrees { get; set; }
    [JsonProperty] public bool RestorePointingAtEnd { get; set; }
    [JsonProperty] public bool DitherBetweenFrames { get; set; }

    /// <summary>Unsaved probe exposures before each NINA batch to skip pointless exposure searches.</summary>
    [JsonProperty] public bool PreCheckSky { get; set; }
    [JsonProperty] public WhenNoFilterFeasibleAction WhenNoFilterFeasible { get; set; }
    [JsonProperty] public OnFilterErrorAction OnFilterError { get; set; }

    public string ProgressText { get; private set; } = "Idle";

    public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token)
    {
        await SkyFlatSessionHost.RunAsync(this, _nina, Parent, null, progress, text =>
        {
            ProgressText = text;
            RaisePropertyChanged(nameof(ProgressText));
        }, null, token).ConfigureAwait(false);
    }

    public override object Clone() => new RunSkyFlatCampaignInstruction(this);

    public override string ToString()
        => $"Category: {Category}, Item: {nameof(RunSkyFlatCampaignInstruction)}, Mode={Mode}, Key={CampaignKey}";
}
