using NINA.Astrometry.Interfaces;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Model;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem.FlatDevice;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using SkyFlatCampaignManager.Core;
using SkyFlatCampaignManager.Core.Acquisition;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Equipment;
using SkyFlatCampaignManager.Core.Errors;

namespace NINA.Plugin.SkyFlatCampaignManager.Adapters;

/// <summary>
/// Runs NINA 3.2's native Twilight Sky Flats (<see cref="SkyFlat"/>) for one filter, with SFCM's save
/// gate injected as the instruction's <see cref="IImageSaveMediator"/>.
///
/// NINA does: exposure search, ADU/twilight exposure compensation, capture, filter change, dither.
/// SFCM does: ROI median + saturation + filter/gain/offset validation before NINA writes the frame,
/// and counting only after NINA's real <see cref="IImageSaveMediator.ImageSaved"/> confirms the file.
/// NINA's loop counter (<c>LoopCondition.CompletedIterations</c>) is never used for counting: in
/// 3.2.0.9001 it advances before each capture and on a silent early exit.
/// </summary>
public sealed class NinaSkyFlatBatchExecutor : ISkyFlatBatchExecutor
{
    private readonly IProfileService _profileService;
    private readonly ICameraMediator _cameraMediator;
    private readonly ITelescopeMediator _telescopeMediator;
    private readonly IImagingMediator _imagingMediator;
    private readonly IImageSaveMediator _imageSaveMediator;
    private readonly IImageHistoryVM _imageHistoryVM;
    private readonly IFilterWheelMediator _filterWheelMediator;
    private readonly ITwilightCalculator _twilightCalculator;
    private readonly ISequenceContainer? _parent;
    private readonly IProgress<ApplicationStatus>? _progress;
    private readonly double _roiFraction;
    private readonly Action<string>? _log;

    public NinaSkyFlatBatchExecutor(
        IProfileService profileService,
        ICameraMediator cameraMediator,
        ITelescopeMediator telescopeMediator,
        IImagingMediator imagingMediator,
        IImageSaveMediator imageSaveMediator,
        IImageHistoryVM imageHistoryVM,
        IFilterWheelMediator filterWheelMediator,
        ITwilightCalculator twilightCalculator,
        ISequenceContainer? parent,
        IProgress<ApplicationStatus>? progress,
        double roiFraction,
        Action<string>? log)
    {
        _profileService = profileService;
        _cameraMediator = cameraMediator;
        _telescopeMediator = telescopeMediator;
        _imagingMediator = imagingMediator;
        _imageSaveMediator = imageSaveMediator;
        _imageHistoryVM = imageHistoryVM;
        _filterWheelMediator = filterWheelMediator;
        _twilightCalculator = twilightCalculator;
        _parent = parent;
        _progress = progress;
        _roiFraction = roiFraction;
        _log = log;
    }

    public bool IsCameraConnected => _cameraMediator.GetInfo()?.Connected == true;
    public bool IsFilterWheelConnected => _filterWheelMediator.GetInfo()?.Connected == true;

    public IDisposable SubscribeSaveConfirmations(Func<object, string, Task> onSaved)
    {
        // NINA raises ImageSaved only after SaveToDisk returned a path (ImageSaveController.DoWork);
        // a failed or timed-out save never raises it. MetaData is the same object SFCM saw in Enqueue.
        void Handler(object? sender, ImageSavedEventArgs e)
        {
            var key = e?.MetaData;
            var path = e?.PathToImage?.LocalPath;
            if (key is null || string.IsNullOrWhiteSpace(path)) return;
            _ = ConfirmAsync(onSaved, key, path);
        }

        _imageSaveMediator.ImageSaved += Handler;
        return new Subscription(() => _imageSaveMediator.ImageSaved -= Handler);
    }

    public async Task<FlatBatchResult> RunBatchAsync(FlatBatchRequest request, CancellationToken cancellationToken)
    {
        var settings = request.Filter;
        var filterInfo = FindFilter(settings.FilterName);

        double? lastFullScale = null;
        var gated = new GatedImageSaveMediator(_imageSaveMediator, async imageData =>
        {
            var stats = await Task.Run(() => NinaFlatImageStatistics.Compute(imageData, _roiFraction)).ConfigureAwait(false);
            if (stats.MaxAdu > 0) lastFullScale = stats.MaxAdu;
            var metaData = imageData.MetaData;
            var decision = await request.Gate.EvaluateAsync(metaData, new FlatFrameObservation
            {
                Statistics = stats,
                FilterName = metaData.FilterWheel.Filter,
                ExposureSeconds = metaData.Image.ExposureTime,
                Gain = metaData.Camera.Gain,
                Offset = metaData.Camera.Offset
            }).ConfigureAwait(false);

            if (decision.Save)
            {
                metaData.GenericHeaders.Add(new StringMetaDataHeader("SFCMVAL", "T", "Validated by SFCM before save"));
                metaData.GenericHeaders.Add(new StringMetaDataHeader("SFCMCAMP", request.CampaignId, "Sky Flat Campaign Id"));
                metaData.GenericHeaders.Add(new StringMetaDataHeader("SFCMKEY", request.CampaignKey, "Sky Flat Campaign key"));
                metaData.GenericHeaders.Add(new StringMetaDataHeader("SFCMVER", PluginIdentity.Version, "SFCM plugin version"));
                metaData.GenericHeaders.Add(new StringMetaDataHeader("SFCMMODE", request.Mode.ToString(), "Morning/Evening mode"));
                metaData.GenericHeaders.Add(new DoubleMetaDataHeader("SFCMADU", stats.MedianAdu, "ROI median ADU"));
                metaData.GenericHeaders.Add(new DoubleMetaDataHeader("SFCMHISF", stats.MedianFraction, "ROI median, fraction of full scale"));
                metaData.GenericHeaders.Add(new DoubleMetaDataHeader("SFCMSAT", stats.SaturatedFraction, "ROI saturated pixel fraction"));
            }
            else
            {
                _log?.Invoke($"{settings.FilterName}: not saved — {decision.Reason}");
            }

            return decision.Save;
        });

        var skyFlat = new SkyFlat(_profileService, _cameraMediator, _telescopeMediator, _imagingMediator,
            gated, _imageHistoryVM, _filterWheelMediator, _twilightCalculator);
        skyFlat.GetSwitchFilterItem().Filter = filterInfo;
        var exposure = skyFlat.GetExposureItem();
        exposure.Gain = settings.Gain;
        exposure.Offset = settings.Offset;
        exposure.Binning = new BinningMode((short)Math.Max(1, settings.BinningX), (short)Math.Max(1, settings.BinningY));
        skyFlat.GetIterations().Iterations = Math.Max(1, request.Count);
        skyFlat.MinExposure = settings.MinExposureSeconds;
        skyFlat.MaxExposure = settings.MaxExposureSeconds;
        skyFlat.HistogramTargetPercentage = settings.TargetHistogramFraction;
        skyFlat.HistogramTolerancePercentage = settings.TargetToleranceFraction;
        skyFlat.ShouldDither = request.Dither;
        if (_parent is not null) skyFlat.AttachNewParent(_parent);

        if (!skyFlat.Validate())
        {
            throw new PluginError($"NINA Sky Flats validation failed for {settings.FilterName}: {string.Join("; ", skyFlat.Issues ?? Enumerable.Empty<string>())}", ErrorCategory.Filter);
        }

        using var readout = ApplyReadoutMode(settings);
        _log?.Invoke($"NINA Sky Flats {settings.FilterName}: {request.Count} frame(s), target {settings.TargetHistogramFraction:P0} ±{settings.TargetToleranceFraction:P0}, {settings.MinExposureSeconds}–{settings.MaxExposureSeconds}s");
        try
        {
            await skyFlat.Execute(_progress ?? new Progress<ApplicationStatus>(), cancellationToken).ConfigureAwait(false);
            return Result(skyFlat, lastFullScale, nativeFailure: false, message: null);
        }
        catch (SequenceEntityFailedException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _log?.Invoke($"NINA Sky Flats stopped for {settings.FilterName}: {ex.Message}");
            return Result(skyFlat, lastFullScale, nativeFailure: true, message: ex.Message);
        }
    }

    /// <summary>
    /// SFCM pre-check exposure: captured with the filter's settings through NINA's imaging mediator,
    /// measured like the save gate, and discarded. It is never handed to any save mediator, so it can
    /// neither be written nor counted.
    /// </summary>
    public async Task<ImageStatisticsResult> ProbeAsync(FilterCampaignSettings settings, double exposureSeconds, CancellationToken cancellationToken)
    {
        var progress = _progress ?? new Progress<ApplicationStatus>();
        using var readout = ApplyReadoutMode(settings);
        var sequence = new CaptureSequence
        {
            ExposureTime = exposureSeconds,
            Binning = new BinningMode((short)Math.Max(1, settings.BinningX), (short)Math.Max(1, settings.BinningY)),
            Gain = settings.Gain,
            Offset = settings.Offset,
            ImageType = CaptureSequence.ImageTypes.FLAT,
            FilterType = FindFilter(settings.FilterName),
            TotalExposureCount = 1
        };

        var exposureData = await _imagingMediator.CaptureImage(sequence, cancellationToken, progress).ConfigureAwait(false);
        var imageData = await exposureData.ToImageData(progress, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => NinaFlatImageStatistics.Compute(imageData, _roiFraction), cancellationToken).ConfigureAwait(false);
    }

    private FilterInfo FindFilter(string filterName)
        => _profileService.ActiveProfile.FilterWheelSettings.FilterWheelFilters
               .FirstOrDefault(f => string.Equals(f.Name, filterName, StringComparison.OrdinalIgnoreCase))
           ?? throw new PluginError($"Filter '{filterName}' not found in the active profile.", ErrorCategory.Filter);

    /// <summary>Applies the per-filter readout mode (if any) and restores the previous one on dispose.</summary>
    private IDisposable ApplyReadoutMode(FilterCampaignSettings settings)
    {
        if (settings.ReadoutMode is not int readoutMode || readoutMode < 0)
        {
            return new Subscription(() => { });
        }

        var previous = _cameraMediator.GetInfo().ReadoutModeForNormalImages;
        _cameraMediator.SetReadoutModeForNormalImages((short)readoutMode);
        return new Subscription(() =>
        {
            try { _cameraMediator.SetReadoutModeForNormalImages(previous); }
            catch (Exception ex) { _log?.Invoke($"Could not restore readout mode: {ex.Message}"); }
        });
    }

    private FlatBatchResult Result(SkyFlat skyFlat, double? lastFullScale, bool nativeFailure, string? message)
    {
        var fullScale = lastFullScale ?? ProfileFullScale();
        var mean = skyFlat.DeterminedHistogramADU;
        return new FlatBatchResult
        {
            NativeFailure = nativeFailure,
            FailureMessage = message,
            LastMeanFraction = mean > 0 && fullScale > 0 ? mean / fullScale : null,
            LastExposureSeconds = skyFlat.GetExposureItem().ExposureTime
        };
    }

    /// <summary>Full scale from the profile's configured camera bit depth (ICameraSettings.BitDepth); null when unset.</summary>
    private double? ProfileFullScale()
    {
        var bitDepth = _profileService.ActiveProfile?.CameraSettings?.BitDepth ?? 0;
        return bitDepth is >= 1 and <= 32 ? Math.Pow(2, bitDepth) - 1 : null;
    }

    private async Task ConfirmAsync(Func<object, string, Task> onSaved, object key, string path)
    {
        try
        {
            await onSaved(key, path).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Error(ex);
            _log?.Invoke($"Save confirmation failed for {path}: {ex.Message}");
        }
    }

    private sealed class Subscription : IDisposable
    {
        private Action? _dispose;
        public Subscription(Action dispose) => _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
