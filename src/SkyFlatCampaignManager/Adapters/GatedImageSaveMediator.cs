using NINA.Core.Model;
using NINA.Image.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;

namespace NINA.Plugin.SkyFlatCampaignManager.Adapters;

/// <summary>
/// <see cref="IImageSaveMediator"/> handed to NINA's native <c>SkyFlat</c> instruction through its
/// public constructor. Every frame the instruction wants to save is first offered to SFCM's gate;
/// only accepted frames are forwarded to NINA's real save queue. Rejected frames are dropped and
/// never written. Events are forwarded to the real mediator, so NINA's own save pipeline (patterns,
/// image history, other plugins) is unchanged for forwarded frames.
///
/// Verified against NINA 3.2 (<c>Version-3.2</c>): <c>SkyFlat</c> calls <c>imageSaveMediator.Enqueue</c>
/// once per frame inside <c>DetermineExposureTime</c> and <c>TakeSkyFlats</c>, and nowhere else.
/// </summary>
public sealed class GatedImageSaveMediator : IImageSaveMediator
{
    private readonly IImageSaveMediator _inner;
    private readonly Func<IImageData, Task<bool>> _gate;

    public GatedImageSaveMediator(IImageSaveMediator inner, Func<IImageData, Task<bool>> gate)
    {
        _inner = inner;
        _gate = gate;
    }

    public async Task Enqueue(IImageData imageData, Task<IRenderedImage> prepareTask, IProgress<ApplicationStatus> progress, CancellationToken token)
    {
        if (!await _gate(imageData).ConfigureAwait(false))
        {
            return;
        }

        await _inner.Enqueue(imageData, prepareTask, progress, token).ConfigureAwait(false);
    }

    public event Func<object, BeforeImageSavedEventArgs, Task> BeforeImageSaved
    {
        add => _inner.BeforeImageSaved += value;
        remove => _inner.BeforeImageSaved -= value;
    }

    public event Func<object, BeforeFinalizeImageSavedEventArgs, Task> BeforeFinalizeImageSaved
    {
        add => _inner.BeforeFinalizeImageSaved += value;
        remove => _inner.BeforeFinalizeImageSaved -= value;
    }

    public event EventHandler<ImageSavedEventArgs> ImageSaved
    {
        add => _inner.ImageSaved += value;
        remove => _inner.ImageSaved -= value;
    }

    /// <summary>A decorator must never shut down NINA's shared save worker.</summary>
    public void Shutdown()
    {
    }

    public void RegisterHandler(IImageSaveController handler)
        => throw new NotSupportedException("The SFCM save gate wraps NINA's registered image save mediator and cannot register a handler.");
}
