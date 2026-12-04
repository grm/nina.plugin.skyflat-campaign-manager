using System.IO;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin.SkyFlatCampaignManager.Adapters;
using NINA.Plugin.SkyFlatCampaignManager.Properties;
using NINA.Profile.Interfaces;
using SkyFlatCampaignManager.Core;
using SkyFlatCampaignManager.Core.Astronomy;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Equipment;
using SkyFlatCampaignManager.Core.Utilities;

namespace NINA.Plugin.SkyFlatCampaignManager.Services;

public static class PluginServiceFactory
{
    public static string ResolveStateDirectory()
    {
        if (!string.IsNullOrWhiteSpace(Settings.Default.StateDirectory))
        {
            return Settings.Default.StateDirectory;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NINA",
            PluginIdentity.ShortName);
    }

    public static CampaignOptions CreateOptionsFromSettings()
    {
        return new CampaignOptions
        {
            PluginEnabled = Settings.Default.PluginEnabled,
            CampaignName = Settings.Default.CampaignName,
            StateDirectory = ResolveStateDirectory(),
            ValidityDays = Settings.Default.ValidityDays,
            AutoStartExpiredCampaign = Settings.Default.AutoStartExpiredCampaign,
            DetailedLogging = Settings.Default.DetailedLogging,
            SunSafetySeparationDegrees = Settings.Default.SunSafetySeparationDegrees,
            EveningWindow = AstronomicalWindowOptions.Create(
                Settings.Default.EveningWindowMinSunAltitude, Settings.Default.EveningWindowMaxSunAltitude),
            MorningWindow = AstronomicalWindowOptions.Create(
                Settings.Default.MorningWindowMinSunAltitude, Settings.Default.MorningWindowMaxSunAltitude)
        };
    }

    public static JsonFilterCampaignConfigRepository CreateFilterConfigRepository()
        => new(new RealFileSystem(), ResolveStateDirectory());

    public static FilterCampaignDefaults CreateFilterDefaults(int? targetOverride = null) => new()
    {
        TargetCount = targetOverride ?? Settings.Default.DefaultTargetCount,
        TargetHistogramFraction = Math.Clamp(Settings.Default.DefaultTargetHistogramPercent / 100.0, 0d, 1d),
        TargetToleranceFraction = Math.Max(0d, Settings.Default.DefaultTargetTolerancePercent / 100.0),
        MinExposureSeconds = PluginIdentity.DefaultMinExposureSeconds,
        MaxExposureSeconds = PluginIdentity.DefaultMaxExposureSeconds,
        Gain = -1,
        Offset = -1,
        BinningX = 1,
        BinningY = 1
    };

    public static List<FilterCampaignSettings> CreateFilterSettings(IProfileService profileService)
    {
        var filters = profileService.ActiveProfile?.FilterWheelSettings?.FilterWheelFilters;
        if (filters is null)
        {
            return new List<FilterCampaignSettings>();
        }

        var profileId = profileService.ActiveProfile?.Id.ToString() ?? "default";
        var saved = CreateFilterConfigRepository().Load(profileId).Filters;
        var names = filters.Where(f => !string.IsNullOrWhiteSpace(f.Name)).Select(f => f.Name).ToList();
        var defaults = CreateFilterDefaults();

        // First-time seed from NINA's Flat Wizard settings (gain/offset/binning/exposure limits).
        var seed = new Dictionary<string, FilterCampaignSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var filter in filters)
        {
            var fw = filter.FlatWizardFilterSettings;
            if (string.IsNullOrWhiteSpace(filter.Name) || fw is null)
            {
                continue;
            }

            seed[filter.Name] = new FilterCampaignSettings
            {
                FilterName = filter.Name,
                Enabled = true,
                Gain = fw.Gain,
                Offset = fw.Offset,
                BinningX = Math.Max(1, (int)(fw.Binning?.X ?? 1)),
                BinningY = Math.Max(1, (int)(fw.Binning?.Y ?? 1)),
                MinExposureSeconds = fw.MinFlatExposureTime > 0 ? fw.MinFlatExposureTime : PluginIdentity.DefaultMinExposureSeconds,
                MaxExposureSeconds = fw.MaxFlatExposureTime > 0 ? fw.MaxFlatExposureTime : PluginIdentity.DefaultMaxExposureSeconds,
                TargetHistogramFraction = defaults.TargetHistogramFraction,
                TargetToleranceFraction = defaults.TargetToleranceFraction,
                TargetCount = defaults.TargetCount
            };
        }

        return JsonFilterCampaignConfigRepository.MergeWithWheel(names, saved, defaults, seed);
    }

    public static void SaveFilterSettings(IProfileService profileService, IEnumerable<FilterCampaignSettings> filters)
    {
        var profileId = profileService.ActiveProfile?.Id.ToString() ?? "default";
        CreateFilterConfigRepository().Save(profileId, filters);
    }

    public static SkyFlatSessionRunner CreateRunner(
        IProfileService profileService,
        ITelescopeMediator telescopeMediator,
        ISkyFlatBatchExecutor executor,
        Action<string>? log = null)
    {
        log ??= m => Logger.Info($"[{PluginIdentity.ShortName}] {m}");
        return new SkyFlatSessionRunner(
            CreateCampaignService(),
            executor,
            new NinaMountPositioningService(profileService, telescopeMediator, log),
            new AstronomicalWindowService(),
            new NinaSunAltitudeProvider(profileService),
            new NinaNotificationService(),
            new SystemClock(),
            log);
    }

    public static ICampaignService CreateCampaignService()
        => new CampaignService(new JsonCampaignRepository(new RealFileSystem(), ResolveStateDirectory()), new SystemClock());

    /// <summary>Current SQM reading from NINA weather data (mag/arcsec²), or null. Never throws.</summary>
    public static double? ReadSqm(IWeatherDataMediator weatherDataMediator)
    {
        try
        {
            var info = weatherDataMediator.GetInfo();
            return info is { Connected: true } && double.IsFinite(info.SkyQuality) ? info.SkyQuality : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Per-filter progress of a campaign for display. Never throws.</summary>
    public static IReadOnlyList<FilterProgressRow> LoadProgress(IProfileService profileService, string? campaignKey)
    {
        try
        {
            var key = string.IsNullOrWhiteSpace(campaignKey) ? "default" : campaignKey;
            var requirement = CreateCampaignService()
                .EvaluateRequirementAsync(key, CreateOptionsFromSettings())
                .GetAwaiter().GetResult();
            return CampaignProgressReport.Build(requirement, CreateFilterSettings(profileService));
        }
        catch (Exception ex)
        {
            Logger.Warning($"[{PluginIdentity.ShortName}] Could not load campaign progress: {ex.Message}");
            return Array.Empty<FilterProgressRow>();
        }
    }
}
