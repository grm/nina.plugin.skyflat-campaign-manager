using SkyFlatCampaignManager.Core.Acquisition;
using SkyFlatCampaignManager.Core.Campaigns;

namespace SkyFlatCampaignManager.Core.Equipment;

/// <summary>
/// Runs one batch of NINA's native Twilight Sky Flats for a single filter. The NINA adapter builds
/// a <c>SkyFlat</c> instruction and hands it a save mediator that asks <see cref="FlatBatchRequest.Gate"/>
/// before forwarding each frame to NINA's real save queue. Exposure search, twilight compensation,
/// capture, filter change and dithering are NINA's; acceptance and counting are SFCM's.
/// </summary>
public interface ISkyFlatBatchExecutor
{
    bool IsCameraConnected { get; }
    bool IsFilterWheelConnected { get; }

    /// <summary>
    /// Subscribes to NINA's "file written" notification. <paramref name="onSaved"/> receives the frame
    /// key previously passed to <see cref="IFlatSaveGate.EvaluateAsync"/> and the written file path.
    /// It is only called after the file exists on disk.
    /// </summary>
    IDisposable SubscribeSaveConfirmations(Func<object, string, Task> onSaved);

    /// <summary>
    /// Runs NINA's Twilight Sky Flats for <see cref="FlatBatchRequest.Count"/> frames. Cancellation is
    /// propagated as <see cref="OperationCanceledException"/>. NINA's own "cannot reach the target"
    /// failures are returned in the result rather than thrown; any other exception is thrown.
    /// </summary>
    Task<FlatBatchResult> RunBatchAsync(FlatBatchRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// One exposure with the filter's settings that is measured and discarded — never offered to any
    /// save mediator. Used by <see cref="Acquisition.SkyPreCheck"/> before a native batch.
    /// </summary>
    Task<ImageStatisticsResult> ProbeAsync(FilterCampaignSettings filter, double exposureSeconds, CancellationToken cancellationToken);
}

public sealed class FlatBatchRequest
{
    public FilterCampaignSettings Filter { get; init; } = new();
    public int Count { get; init; }
    public CampaignMode Mode { get; init; }
    public string CampaignId { get; init; } = string.Empty;
    public string CampaignKey { get; init; } = string.Empty;
    public bool Dither { get; init; }
    public IFlatSaveGate Gate { get; init; } = null!;
}

public sealed class FlatBatchResult
{
    /// <summary>NINA stopped the batch with its own failure (exposure search failed or the predicted exposure left the limits).</summary>
    public bool NativeFailure { get; init; }

    public string? FailureMessage { get; init; }

    /// <summary>Last mean level NINA measured, as a fraction of full scale, when known.</summary>
    public double? LastMeanFraction { get; init; }

    /// <summary>Last exposure NINA tried during its exposure search, when known.</summary>
    public double? LastExposureSeconds { get; init; }
}

/// <summary>Decides, before NINA writes it, whether a frame may be saved.</summary>
public interface IFlatSaveGate
{
    /// <param name="frameKey">Opaque reference that identifies the frame in the later save confirmation.</param>
    Task<FlatGateDecision> EvaluateAsync(object frameKey, FlatFrameObservation frame);
}

public sealed class FlatFrameObservation
{
    public ImageStatisticsResult Statistics { get; init; } = new();
    public string FilterName { get; init; } = string.Empty;
    public double ExposureSeconds { get; init; }
    public int Gain { get; init; } = -1;
    public int Offset { get; init; } = -1;
}

public sealed class FlatGateDecision
{
    /// <summary>True: forward the frame to NINA's save queue. False: drop it; nothing is written.</summary>
    public bool Save { get; init; }

    public string Reason { get; init; } = string.Empty;
    public FlatValidationResult? Validation { get; init; }
}

public interface IMountPositioningService
{
    bool IsConnected { get; }
    Task EnsureSafePointingAsync(MountPointingRequest request, CancellationToken cancellationToken = default);
    Task RestoreIfRequestedAsync(CancellationToken cancellationToken = default);
}

public sealed class MountPointingRequest
{
    public MountPointingMode Mode { get; init; }
    public TrackingMode Tracking { get; init; }
    public double? AltitudeDegrees { get; init; }
    public double? AzimuthDegrees { get; init; }
    public double? SunOffsetDegrees { get; init; }
    public double MinSunSeparationDegrees { get; init; } = PluginIdentity.DefaultSunSafetySeparationDegrees;
    public bool RestoreAtEnd { get; init; }
}

public sealed class NoOpMountPositioningService : IMountPositioningService
{
    public bool IsConnected => false;
    public Task EnsureSafePointingAsync(MountPointingRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RestoreIfRequestedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
