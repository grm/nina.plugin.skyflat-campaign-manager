using NINA.Astrometry.Interfaces;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.SkyFlatCampaignManager.Adapters;
using NINA.Plugin.SkyFlatCampaignManager.Properties;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Container;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using SkyFlatCampaignManager.Core;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Equipment;

namespace NINA.Plugin.SkyFlatCampaignManager.Services;

/// <summary>Sequencer-editable session settings shared by the container and the legacy instruction.</summary>
public interface ISkyFlatRunSettings
{
    string CampaignKey { get; }
    CampaignMode Mode { get; }
    FilterOrderStrategyKind FilterStrategy { get; }
    double MaxDurationMinutes { get; }
    bool AllowWaitForSky { get; }
    double MaxWaitMinutes { get; }
    bool AdaptiveProbeWait { get; }
    double MinProbeWaitSeconds { get; }
    double MaxProbeWaitSeconds { get; }
    bool SkipLateEveningStart { get; }
    double LatestEveningStartSunAltitudeDegrees { get; }
    bool UseSqm { get; }
    MountPointingMode PointingMode { get; }
    TrackingMode Tracking { get; }
    double TargetAltitudeDegrees { get; }
    double TargetAzimuthDegrees { get; }
    double SunOffsetDegrees { get; }
    bool RestorePointingAtEnd { get; }
    bool DitherBetweenFrames { get; }
    bool PreCheckSky { get; }
    WhenNoFilterFeasibleAction WhenNoFilterFeasible { get; }
    OnFilterErrorAction OnFilterError { get; }
}

/// <summary>NINA services needed to run a session (all MEF-imported by the sequencer entity).</summary>
public sealed class SkyFlatNinaServices
{
    public required IProfileService Profile { get; init; }
    public required ICameraMediator Camera { get; init; }
    public required IFilterWheelMediator FilterWheel { get; init; }
    public required ITelescopeMediator Telescope { get; init; }
    public required IImagingMediator Imaging { get; init; }
    public required IImageSaveMediator ImageSave { get; init; }
    public required IImageHistoryVM ImageHistory { get; init; }
    public required IWeatherDataMediator Weather { get; init; }
    public required ITwilightCalculator Twilight { get; init; }
    public required IApplicationStatusMediator ApplicationStatus { get; init; }
}

public static class SkyFlatSessionHost
{
    /// <returns>The session result, or null when the plugin is disabled.</returns>
    public static async Task<SkyFlatSessionResult?> RunAsync(
        ISkyFlatRunSettings settings,
        SkyFlatNinaServices nina,
        ISequenceContainer? parent,
        ISkyFlatSessionEventSink? eventSink,
        IProgress<ApplicationStatus>? progress,
        Action<string> setProgressText,
        Action<SkyFlatSessionProgress>? onProgress,
        CancellationToken token)
    {
        if (!Settings.Default.PluginEnabled)
        {
            setProgressText("Plugin disabled");
            return null;
        }

        void Log(string m) => Logger.Info($"[{PluginIdentity.ShortName}] {m}");
        var options = PluginServiceFactory.CreateOptionsFromSettings();
        var executor = new NinaSkyFlatBatchExecutor(nina.Profile, nina.Camera, nina.Telescope, nina.Imaging,
            nina.ImageSave, nina.ImageHistory, nina.FilterWheel, nina.Twilight, parent, progress, options.RoiFraction, Log);
        var runner = PluginServiceFactory.CreateRunner(nina.Profile, nina.Telescope, executor, Log);
        var request = new SkyFlatSessionRequest
        {
            CampaignKey = string.IsNullOrWhiteSpace(settings.CampaignKey) ? "default" : settings.CampaignKey,
            ProfileId = nina.Profile.ActiveProfile.Id.ToString(),
            Mode = settings.Mode,
            Strategy = settings.FilterStrategy,
            MaxDurationMinutes = settings.MaxDurationMinutes,
            AllowWaitForSky = settings.AllowWaitForSky,
            MaxWaitMinutes = settings.MaxWaitMinutes,
            AdaptiveProbeWait = settings.AdaptiveProbeWait,
            MinProbeWaitSeconds = settings.MinProbeWaitSeconds,
            MaxProbeWaitSeconds = settings.MaxProbeWaitSeconds,
            SkipLateEveningStart = settings.SkipLateEveningStart,
            LatestEveningStartSunAltitudeDegrees = settings.LatestEveningStartSunAltitudeDegrees,
            WhenNoFilterFeasible = settings.WhenNoFilterFeasible,
            OnFilterError = settings.OnFilterError,
            DitherBetweenFrames = settings.DitherBetweenFrames,
            PreCheckSky = settings.PreCheckSky,
            Options = options,
            Filters = PluginServiceFactory.CreateFilterSettings(nina.Profile),
            EventSink = eventSink,
            SqmReader = settings.UseSqm ? () => PluginServiceFactory.ReadSqm(nina.Weather) : null,
            Pointing = new MountPointingRequest
            {
                Mode = settings.PointingMode,
                Tracking = settings.Tracking,
                AltitudeDegrees = settings.TargetAltitudeDegrees,
                AzimuthDegrees = settings.TargetAzimuthDegrees,
                SunOffsetDegrees = settings.SunOffsetDegrees,
                MinSunSeparationDegrees = Settings.Default.SunSafetySeparationDegrees,
                RestoreAtEnd = settings.RestorePointingAtEnd
            }
        };

        // NINA's application-status bar is persistent until the publishing source clears it.
        // Progress<T> callbacks may be marshalled asynchronously, so serialize status publishing
        // and teardown to prevent a late callback from re-posting stale SFCM text after completion.
        var statusSync = new object();
        var statusActive = true;
        var progressAdapter = new Progress<SkyFlatSessionProgress>(p =>
        {
            lock (statusSync)
            {
                if (!statusActive) return;
                onProgress?.Invoke(p);
                var text = FormatProgress(p);
                setProgressText(text);
                progress?.Report(new ApplicationStatus { Status = $"[{PluginIdentity.ShortName}] {text}" });
                nina.ApplicationStatus.StatusUpdate(new ApplicationStatus { Source = PluginIdentity.ShortName, Status = text });
            }
        });

        try
        {
            var result = await runner.RunAsync(request, progressAdapter, token).ConfigureAwait(false);
            lock (statusSync)
            {
                setProgressText($"{result.FinalState}: {result.StopReason} (validated this session={result.AcceptedThisSession}, rejected before save={result.RejectedThisSession}, remaining={result.Campaign?.TotalRemaining ?? 0})");
            }

            return result;
        }
        finally
        {
            // Clear both status channels immediately when SFCM yields control back to NINA.
            lock (statusSync)
            {
                statusActive = false;
                progress?.Report(new ApplicationStatus { Status = string.Empty });
                nina.ApplicationStatus.StatusUpdate(new ApplicationStatus { Source = PluginIdentity.ShortName, Status = string.Empty });
            }
        }
    }

    private static string FormatProgress(SkyFlatSessionProgress p)
    {
        var level = p.MeasuredHistogramFraction is { } frac ? $"{frac * 100.0:F1}%/{p.MeasuredAdu:F0}ADU" : "n/a";
        return $"{p.State}: {p.CurrentFilter} level={level} exp={p.ExposureSeconds:F3}s validated={p.Accepted} rem={p.Remaining} — {p.StatusMessage}";
    }
}
