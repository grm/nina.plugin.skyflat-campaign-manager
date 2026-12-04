using System.ComponentModel.Composition;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using NINA.Core.Utility.Notification;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Model;
using NINA.Plugin.SkyFlatCampaignManager.Adapters;
using NINA.Plugin.SkyFlatCampaignManager.Services;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem;
using NINA.WPF.Base.Interfaces.Mediator;
using SkyFlatCampaignManager.Core;

namespace NINA.Plugin.SkyFlatCampaignManager.Sequencer.Instructions;

[ExportMetadata("Name", "Sky Flat Diagnostic")]
[ExportMetadata("Description", "Checks camera, filter wheel, SQM, paths, sun altitude and campaign progress. Optional test exposure measured exactly like SFCM's save gate (not saved).")]
[ExportMetadata("Icon", "Plugin_Test_SVG")]
[ExportMetadata("Category", "Sky Flat Campaign Manager")]
[Export(typeof(ISequenceItem))]
[JsonObject(MemberSerialization.OptIn)]
public class SkyFlatDiagnosticInstruction : SequenceItem
{
    private readonly IProfileService _profileService;
    private readonly ICameraMediator _cameraMediator;
    private readonly IFilterWheelMediator _filterWheelMediator;
    private readonly IWeatherDataMediator _weatherDataMediator;
    private readonly IImagingMediator _imagingMediator;

    [ImportingConstructor]
    public SkyFlatDiagnosticInstruction(
        IProfileService profileService,
        ICameraMediator cameraMediator,
        IFilterWheelMediator filterWheelMediator,
        IWeatherDataMediator weatherDataMediator,
        IImagingMediator imagingMediator)
    {
        _profileService = profileService;
        _cameraMediator = cameraMediator;
        _filterWheelMediator = filterWheelMediator;
        _weatherDataMediator = weatherDataMediator;
        _imagingMediator = imagingMediator;
        TakeTestImage = true;
        TestExposureSeconds = 0.5;
        CampaignKey = "default";
    }

    private SkyFlatDiagnosticInstruction(SkyFlatDiagnosticInstruction copyMe) : this(
        copyMe._profileService,
        copyMe._cameraMediator,
        copyMe._filterWheelMediator,
        copyMe._weatherDataMediator,
        copyMe._imagingMediator)
    {
        CopyMetaData(copyMe);
        TakeTestImage = copyMe.TakeTestImage;
        TestExposureSeconds = copyMe.TestExposureSeconds;
        CampaignKey = copyMe.CampaignKey;
    }

    [JsonProperty] public bool TakeTestImage { get; set; }
    [JsonProperty] public double TestExposureSeconds { get; set; }
    [JsonProperty] public string CampaignKey { get; set; }

    public string LastReport { get; private set; } = string.Empty;

    public override async Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{PluginIdentity.DisplayName} diagnostic");
        sb.AppendLine($"State dir: {PluginServiceFactory.ResolveStateDirectory()}");
        sb.AppendLine($"Camera connected: {_cameraMediator.GetInfo()?.Connected == true}");
        sb.AppendLine($"Filter wheel connected: {_filterWheelMediator.GetInfo()?.Connected == true}");
        sb.AppendLine($"Profile camera bit depth: {_profileService.ActiveProfile.CameraSettings.BitDepth}");

        var sqm = PluginServiceFactory.ReadSqm(_weatherDataMediator);
        sb.AppendLine(sqm is { } q ? $"SQM/SkyQuality: {q:F2} mag/arcsec²" : "SQM/SkyQuality: unavailable (optional)");

        var sun = new NinaSunAltitudeProvider(_profileService);
        sb.AppendLine($"Sun altitude: {sun.GetSunAltitudeDegrees(DateTime.UtcNow):F2}°");

        var path = _profileService.ActiveProfile.ImageFileSettings.FilePath;
        sb.AppendLine($"Image path set: {!string.IsNullOrWhiteSpace(path)}");
        sb.AppendLine($"Image path exists: {!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)}");

        sb.AppendLine($"Campaign '{CampaignKey}' (validated / target, minimum, remaining):");
        foreach (var row in PluginServiceFactory.LoadProgress(_profileService, CampaignKey))
        {
            sb.AppendLine($"  {row.FilterName}: {row.Validated}/{row.Target}, min {row.Minimum}, remaining {row.Remaining} — {row.Status}");
        }

        if (TakeTestImage && _cameraMediator.GetInfo()?.Connected == true)
        {
            var filterInfo = _filterWheelMediator.GetInfo()?.SelectedFilter;
            var capture = new CaptureSequence
            {
                ExposureTime = TestExposureSeconds,
                Binning = new BinningMode(1, 1),
                ImageType = CaptureSequence.ImageTypes.FLAT,
                FilterType = filterInfo,
                TotalExposureCount = 1
            };
            var exposureData = await _imagingMediator.CaptureImage(capture, token, progress).ConfigureAwait(false);
            var imageData = await exposureData.ToImageData(progress, token).ConfigureAwait(false);
            var stats = NinaFlatImageStatistics.Compute(imageData, PluginIdentity.DefaultRoiFraction);
            if (stats.IsCorrupted)
            {
                sb.AppendLine($"Test capture unusable: {stats.CorruptionReason}");
            }
            else
            {
                sb.AppendLine($"Test capture ({filterInfo?.Name ?? "current filter"}, {TestExposureSeconds}s, not saved):");
                sb.AppendLine($"  ROI median {stats.MedianFraction * 100.0:F1}% / {stats.MedianAdu:F0} ADU (full scale {stats.MaxAdu:F0})");
                sb.AppendLine($"  ROI saturated pixels {stats.SaturatedFraction:P2}");
                if (stats.MedianAdu > 0)
                {
                    var proportional = TestExposureSeconds * PluginIdentity.DefaultTargetHistogramFraction / Math.Max(1e-6, stats.MedianFraction);
                    sb.AppendLine($"  Linear estimate for {PluginIdentity.DefaultTargetHistogramFraction:P0}: {proportional:F3}s (indicative; NINA's Sky Flats searches the real value)");
                }
            }
        }

        LastReport = sb.ToString();
        RaisePropertyChanged(nameof(LastReport));
        var preview = LastReport.Length > 600 ? LastReport[..600] + "…" : LastReport;
        Notification.ShowInformation(preview);
        progress?.Report(new ApplicationStatus { Status = "SFCM diagnostic complete" });
    }

    public override object Clone() => new SkyFlatDiagnosticInstruction(this);

    public override string ToString()
        => $"Category: {Category}, Item: {nameof(SkyFlatDiagnosticInstruction)}";
}
