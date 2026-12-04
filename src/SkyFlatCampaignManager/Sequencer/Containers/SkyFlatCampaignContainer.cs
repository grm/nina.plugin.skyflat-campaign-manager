using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Windows.Input;
using Newtonsoft.Json;
using NINA.Astrometry.Interfaces;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.SkyFlatCampaignManager.Services;
using NINA.Plugin.SkyFlatCampaignManager.ViewModels;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using SkyFlatCampaignManager.Core;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Filters;

namespace NINA.Plugin.SkyFlatCampaignManager.Sequencer.Containers;

[ExportMetadata("Name", "Sky Flat Campaign Container")]
[ExportMetadata("Description", "Runs a multi-day sky-flat campaign with NINA's Twilight Sky Flats, SFCM validation before save, persistent per-filter progress and blocking custom event containers.")]
[ExportMetadata("Icon", "BrightnessSVG")]
[ExportMetadata("Category", "Sky Flat Campaign Manager")]
[Export(typeof(ISequenceItem))]
[Export(typeof(ISequenceContainer))]
[JsonObject(MemberSerialization.OptIn)]
public sealed class SkyFlatCampaignContainer : SequentialContainer, ISkyFlatSessionEventSink, ISkyFlatRunSettings
{
    private readonly SkyFlatNinaServices _nina;
    private IProgress<ApplicationStatus>? _activeProgress;
    private FilterOrderStrategyKind _filterStrategy;
    private IReadOnlyList<FilterProgressRow> _filterProgress = Array.Empty<FilterProgressRow>();

    [JsonProperty] public SkyFlatEventContainer CampaignRequiredContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer CampaignNotRequiredContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer BeforeWaitContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer AfterWaitContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer BeforeFilterContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer AfterFilterContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer CampaignCompletedContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer SessionIncompleteContainer { get; set; }
    [JsonProperty] public SkyFlatEventContainer ErrorContainer { get; set; }

    [ImportingConstructor]
    public SkyFlatCampaignContainer(
        IProfileService profileService,
        ICameraMediator cameraMediator,
        IFilterWheelMediator filterWheelMediator,
        ITelescopeMediator telescopeMediator,
        IImagingMediator imagingMediator,
        IImageSaveMediator imageSaveMediator,
        IImageHistoryVM imageHistoryVM,
        IWeatherDataMediator weatherDataMediator,
        IApplicationStatusMediator applicationStatusMediator,
        ITwilightCalculator twilightCalculator)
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

    private SkyFlatCampaignContainer(SkyFlatNinaServices nina) : base()
    {
        _nina = nina;
        RefreshProgressCommand = new PluginRelayCommand(RefreshFilterProgress);

        Mode = CampaignMode.Automatic;
        FilterStrategy = FilterOrderStrategyKind.Manual;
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

        CampaignRequiredContainer = NewEvent(SkyFlatEventType.CampaignRequired);
        CampaignNotRequiredContainer = NewEvent(SkyFlatEventType.CampaignNotRequired);
        BeforeWaitContainer = NewEvent(SkyFlatEventType.BeforeWait);
        AfterWaitContainer = NewEvent(SkyFlatEventType.AfterWait);
        BeforeFilterContainer = NewEvent(SkyFlatEventType.BeforeFilter);
        AfterFilterContainer = NewEvent(SkyFlatEventType.AfterFilter);
        CampaignCompletedContainer = NewEvent(SkyFlatEventType.CampaignCompleted);
        SessionIncompleteContainer = NewEvent(SkyFlatEventType.SessionIncomplete);
        ErrorContainer = NewEvent(SkyFlatEventType.Error);
    }

    private SkyFlatCampaignContainer(SkyFlatCampaignContainer copyMe) : this(copyMe._nina)
    {
        CopyMetaData(copyMe);
        Mode = copyMe.Mode;
        FilterStrategy = copyMe.FilterStrategy;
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

        CampaignRequiredContainer = CloneEvent(copyMe.CampaignRequiredContainer);
        CampaignNotRequiredContainer = CloneEvent(copyMe.CampaignNotRequiredContainer);
        BeforeWaitContainer = CloneEvent(copyMe.BeforeWaitContainer);
        AfterWaitContainer = CloneEvent(copyMe.AfterWaitContainer);
        BeforeFilterContainer = CloneEvent(copyMe.BeforeFilterContainer);
        AfterFilterContainer = CloneEvent(copyMe.AfterFilterContainer);
        CampaignCompletedContainer = CloneEvent(copyMe.CampaignCompletedContainer);
        SessionIncompleteContainer = CloneEvent(copyMe.SessionIncompleteContainer);
        ErrorContainer = CloneEvent(copyMe.ErrorContainer);

        // Mirror NINA/Target Scheduler clone semantics for a real SequenceContainer.
        Items = new ObservableCollection<ISequenceItem>(copyMe.Items.Select(i => (ISequenceItem)i.Clone()));
        Conditions = new ObservableCollection<ISequenceCondition>(copyMe.Conditions.Select(c => (ISequenceCondition)c.Clone()));
        Triggers = new ObservableCollection<ISequenceTrigger>(copyMe.Triggers.Select(t => (ISequenceTrigger)t.Clone()));

        foreach (var item in Items) item.AttachNewParent(this);
        foreach (var condition in Conditions) condition.AttachNewParent(this);
        foreach (var trigger in Triggers) trigger.AttachNewParent(this);
    }

    [JsonProperty] public CampaignMode Mode { get; set; }

    /// <summary>Filter order strategy. Shown in the container; Manual is never replaced by another strategy.</summary>
    [JsonProperty]
    public FilterOrderStrategyKind FilterStrategy
    {
        get => _filterStrategy;
        set
        {
            _filterStrategy = value;
            RaisePropertyChanged(nameof(FilterStrategy));
            RaisePropertyChanged(nameof(FilterStrategyDescription));
        }
    }

    public string FilterStrategyDescription => FilterOrderStrategyDescriptions.Describe(_filterStrategy);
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
    public SkyFlatEventContext EventContext { get; } = new();

    public int FlatsRemaining => EventContext.TotalRemaining;
    public int FlatsRequired => EventContext.TotalRequired;
    public int FlatsAccepted => EventContext.TotalAccepted;
    public string CurrentFilter => EventContext.Filter;
    public string LastStopReason => EventContext.StopReason;
    public string EventMessage => EventContext.EventMessage;

    /// <summary>Per-filter validated / target / minimum / remaining, read from the persisted campaign.</summary>
    public IReadOnlyList<FilterProgressRow> FilterProgressRows
    {
        get => _filterProgress;
        private set { _filterProgress = value; RaisePropertyChanged(nameof(FilterProgressRows)); }
    }

    public ICommand RefreshProgressCommand { get; }

    private SkyFlatEventContainer NewEvent(SkyFlatEventType type) => new(type, this);

    private SkyFlatEventContainer CloneEvent(SkyFlatEventContainer source)
    {
        var clone = source.CloneDetached();
        clone.ResetParent(this);
        return clone;
    }

    public override void Initialize()
    {
        foreach (var c in EventContainers()) c.Initialize();
        base.Initialize();
        RefreshFilterProgress();
    }

    public override void ResetProgress()
    {
        foreach (var c in EventContainers()) c.ResetProgress();
        SetProgressText("Idle");
        base.ResetProgress();
    }

    public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token)
    {
        _activeProgress = progress;
        EventContext.CampaignKey = string.IsNullOrWhiteSpace(CampaignKey) ? "default" : CampaignKey;
        EventContext.Mode = Mode.ToString();
        SkyFlatEventContextAccessor.Set(EventContext);

        try
        {
            var result = await SkyFlatSessionHost.RunAsync(this, _nina, this, this, progress, SetProgressText,
                p =>
                {
                    EventContext.ApplyProgress(p);
                    RaiseContextProperties();
                }, token).ConfigureAwait(false);

            if (result is not null)
            {
                EventContext.AcceptedThisSession = result.AcceptedThisSession;
                EventContext.RejectedThisSession = result.RejectedThisSession;
                EventContext.StopReason = result.StopReason;
                EventContext.ApplyCampaign(result.Campaign);
                RaiseContextProperties();
            }
        }
        finally
        {
            _activeProgress = null;
            SkyFlatEventContextAccessor.Clear(EventContext);
            RefreshFilterProgress();
        }
    }

    public async Task OnEventAsync(SkyFlatSessionEvent sessionEvent, CancellationToken cancellationToken)
    {
        EventContext.ApplyEvent(sessionEvent);
        RefreshFilterProgress();

        var container = sessionEvent.Kind switch
        {
            SkyFlatSessionEventKind.CampaignRequired => CampaignRequiredContainer,
            SkyFlatSessionEventKind.CampaignNotRequired => CampaignNotRequiredContainer,
            SkyFlatSessionEventKind.BeforeWait => BeforeWaitContainer,
            SkyFlatSessionEventKind.AfterWait => AfterWaitContainer,
            SkyFlatSessionEventKind.BeforeFilter => BeforeFilterContainer,
            SkyFlatSessionEventKind.AfterFilter => AfterFilterContainer,
            SkyFlatSessionEventKind.CampaignCompleted => CampaignCompletedContainer,
            SkyFlatSessionEventKind.SessionIncomplete => SessionIncompleteContainer,
            SkyFlatSessionEventKind.Error => ErrorContainer,
            _ => null
        };

        if (container is null) return;

        EventContext.EventMessage = SkyFlatEventMessageFormatter.ResolveTemplate(container.MessageTemplate, sessionEvent);
        RaiseContextProperties();

        // Ground Station's $INSTRUCTION_SET$ token resolves the direct parent container name.
        // Publishing the contextual event text as this Name gives NINA 3.2 users dynamic SFCM
        // values without taking a dependency on Ground Station or NINA 3.3's symbol broker.
        container.Name = EventContext.EventMessage;
        await ExecuteEventContainer(container, _activeProgress, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteEventContainer(
        SkyFlatEventContainer container,
        IProgress<ApplicationStatus>? progress,
        CancellationToken token)
    {
        if (container.Items?.Count <= 0) return;
        container.ResetParent(this);
        container.ResetProgress();
        Logger.Info($"[{PluginIdentity.ShortName}] Event container '{container.Name}' starting");
        await container.Execute(progress!, token).ConfigureAwait(false);
        Logger.Info($"[{PluginIdentity.ShortName}] Event container '{container.Name}' finished");
    }

    private void RefreshFilterProgress()
        => FilterProgressRows = PluginServiceFactory.LoadProgress(_nina.Profile, CampaignKey);

    private void SetProgressText(string text)
    {
        ProgressText = text;
        RaisePropertyChanged(nameof(ProgressText));
    }

    private IEnumerable<SkyFlatEventContainer> EventContainers()
    {
        yield return CampaignRequiredContainer;
        yield return CampaignNotRequiredContainer;
        yield return BeforeWaitContainer;
        yield return AfterWaitContainer;
        yield return BeforeFilterContainer;
        yield return AfterFilterContainer;
        yield return CampaignCompletedContainer;
        yield return SessionIncompleteContainer;
        yield return ErrorContainer;
    }

    private void RaiseContextProperties()
    {
        RaisePropertyChanged(nameof(FlatsRemaining));
        RaisePropertyChanged(nameof(FlatsRequired));
        RaisePropertyChanged(nameof(FlatsAccepted));
        RaisePropertyChanged(nameof(CurrentFilter));
        RaisePropertyChanged(nameof(LastStopReason));
        RaisePropertyChanged(nameof(EventMessage));
    }

    public override object Clone() => new SkyFlatCampaignContainer(this);

    public override string ToString()
        => $"Category: {Category}, Item: {nameof(SkyFlatCampaignContainer)}, Mode={Mode}, Key={CampaignKey}";
}
