using SkyFlatCampaignManager.Core.Acquisition;
using SkyFlatCampaignManager.Core.Campaigns;
using SkyFlatCampaignManager.Core.Equipment;
using SkyFlatCampaignManager.Core.Utilities;

namespace SkyFlatCampaignManager.UnitTests;

internal sealed class TestClock : IClock
{
    public DateTime UtcNow { get; set; } = new(2026, 9, 26, 18, 0, 0, DateTimeKind.Utc);
    public DateTime LocalNow => UtcNow;
}

internal sealed class MemoryFileSystem : IFileSystem
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    public bool FileExists(string path) { lock (_files) return _files.ContainsKey(path); }
    public bool DirectoryExists(string path) => true;
    public void CreateDirectory(string path) { }
    public string ReadAllText(string path) { lock (_files) return _files[path]; }
    public void WriteAllText(string path, string contents) { lock (_files) _files[path] = contents; }
    public void WriteAllBytes(string path, byte[] contents) { lock (_files) _files[path] = Convert.ToBase64String(contents); }
    public byte[] ReadAllBytes(string path) { lock (_files) return Convert.FromBase64String(_files[path]); }

    public void Replace(string sourceFileName, string destinationFileName, string? destinationBackupFileName)
    {
        lock (_files)
        {
            if (destinationBackupFileName is not null && _files.TryGetValue(destinationFileName, out var old))
                _files[destinationBackupFileName] = old;
            _files[destinationFileName] = _files[sourceFileName];
            _files.Remove(sourceFileName);
        }
    }

    public void Delete(string path) { lock (_files) _files.Remove(path); }
    public void Copy(string source, string destination, bool overwrite) { lock (_files) _files[destination] = _files[source]; }
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern) { lock (_files) return _files.Keys.ToList(); }
}

internal static class CampaignTestExtensions
{
    private static int _sequence;

    /// <summary>Records one validated, NINA-confirmed flat with a unique file path.</summary>
    public static async Task<CampaignState> AcceptFlatAsync(
        this ICampaignService service,
        string campaignKey,
        string filterName,
        double exposureSeconds,
        double measuredAdu,
        double? measuredHistogramFraction = null,
        double? sunAltitudeDegrees = null)
    {
        var outcome = await service.RecordSavedFlatAsync(campaignKey, new SavedFlatRecord
        {
            Path = $"/flats/{campaignKey}/{filterName}/{Interlocked.Increment(ref _sequence)}.fits",
            FilterName = filterName,
            ExposureSeconds = exposureSeconds,
            MedianAdu = measuredAdu,
            MedianFraction = measuredHistogramFraction ?? measuredAdu / 65535d,
            SunAltitudeDegrees = sunAltitudeDegrees
        });
        return outcome.Campaign!;
    }
}

/// <summary>One frame NINA's Twilight Sky Flats would offer to its save mediator.</summary>
internal sealed record FakeFrame(double MedianFraction = 0.5, double Saturated = 0, bool SaveSucceeds = true, string? Filter = null);

internal enum FakeBatchEnd
{
    /// <summary>NINA's loop ran to completion.</summary>
    Normal,

    /// <summary>NINA threw SequenceEntityFailedException (exposure search failed / prediction out of range).</summary>
    NativeFailure,

    /// <summary>NINA 3.2.0.9001: loop exits with "success" after a predicted exposure left [min, max].</summary>
    SilentEarlyExit,

    /// <summary>Keep "exposing" until the batch is cancelled.</summary>
    RunUntilCancelled
}

internal sealed class FakeBatch
{
    public List<FakeFrame> Frames { get; init; } = new();
    public FakeBatchEnd End { get; init; } = FakeBatchEnd.Normal;
    public double? LastMeanFraction { get; init; }
    public Action? AfterFrames { get; init; }
}

/// <summary>
/// Stand-in for NINA's Twilight Sky Flats: offers frames to the SFCM gate exactly like the injected
/// save mediator does, "writes" only forwarded frames that succeed, then raises the save confirmation.
/// </summary>
internal sealed class FakeSkyFlatExecutor : ISkyFlatBatchExecutor
{
    private readonly Dictionary<string, Queue<FakeBatch>> _scripts = new(StringComparer.OrdinalIgnoreCase);
    private Func<object, string, Task>? _onSaved;
    private int _fileNumber;

    public bool IsCameraConnected { get; set; } = true;
    public bool IsFilterWheelConnected { get; set; } = true;
    public List<(string Filter, int Count)> Batches { get; } = new();
    public List<string> WrittenFiles { get; } = new();
    public int FramesOffered { get; private set; }
    public List<(object Key, string Path)> UnconfirmedWrites { get; } = new();
    public int ActiveSubscriptions { get; private set; }

    /// <summary>Pre-check probe level by (filter, exposure). Default: a well-exposed frame, so batches run.</summary>
    public Func<string, double, double> ProbeLevel { get; set; } = (_, _) => 0.5;
    public List<(string Filter, double Exposure)> Probes { get; } = new();

    public Task<ImageStatisticsResult> ProbeAsync(FilterCampaignSettings filter, double exposureSeconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Probes.Add((filter.FilterName, exposureSeconds));
        return Task.FromResult(Stats(ProbeLevel(filter.FilterName, exposureSeconds)));
    }

    public FakeSkyFlatExecutor Script(string filter, params FakeBatch[] batches)
    {
        if (!_scripts.TryGetValue(filter, out var queue)) _scripts[filter] = queue = new Queue<FakeBatch>();
        foreach (var b in batches) queue.Enqueue(b);
        return this;
    }

    public IDisposable SubscribeSaveConfirmations(Func<object, string, Task> onSaved)
    {
        _onSaved = onSaved;
        ActiveSubscriptions++;
        return new Unsubscribe(() => { ActiveSubscriptions--; _onSaved = null; });
    }

    public async Task<FlatBatchResult> RunBatchAsync(FlatBatchRequest request, CancellationToken cancellationToken)
    {
        var filter = request.Filter.FilterName;
        Batches.Add((filter, request.Count));
        var batch = _scripts.TryGetValue(filter, out var queue) && queue.Count > 0
            ? queue.Dequeue()
            : new FakeBatch { Frames = Enumerable.Range(0, request.Count).Select(_ => new FakeFrame()).ToList() };

        foreach (var frame in batch.Frames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FramesOffered++;
            var key = new object();
            var decision = await request.Gate.EvaluateAsync(key, new FlatFrameObservation
            {
                Statistics = Stats(frame.MedianFraction, frame.Saturated),
                FilterName = frame.Filter ?? filter,
                ExposureSeconds = 1.5,
                Gain = request.Filter.Gain,
                Offset = request.Filter.Offset
            });

            if (!decision.Save || !frame.SaveSucceeds) continue;
            var path = $"/flats/{filter}/{Interlocked.Increment(ref _fileNumber)}.fits";
            WrittenFiles.Add(path);
            if (_onSaved is { } confirm) await confirm(key, path);
            else UnconfirmedWrites.Add((key, path));
        }

        batch.AfterFrames?.Invoke();
        switch (batch.End)
        {
            case FakeBatchEnd.RunUntilCancelled:
                await Task.Delay(Timeout.Infinite, cancellationToken);
                break;
            case FakeBatchEnd.NativeFailure:
                return new FlatBatchResult { NativeFailure = true, FailureMessage = "Light too bright/dim", LastMeanFraction = batch.LastMeanFraction };
        }

        return new FlatBatchResult { LastMeanFraction = batch.LastMeanFraction };
    }

    public static ImageStatisticsResult Stats(double medianFraction, double saturated = 0) => new()
    {
        MedianAdu = medianFraction * 65535,
        MeanAdu = medianFraction * 65535,
        SaturatedFraction = saturated,
        SamplePixelCount = 1000,
        MaxAdu = 65535
    };

    private sealed class Unsubscribe : IDisposable
    {
        private Action? _action;
        public Unsubscribe(Action action) => _action = action;
        public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
    }
}

internal sealed class RecordingSink : ISkyFlatSessionEventSink
{
    public List<SkyFlatSessionEvent> Events { get; } = new();
    public Func<SkyFlatSessionEvent, Task>? OnEvent { get; set; }

    public async Task OnEventAsync(SkyFlatSessionEvent sessionEvent, CancellationToken cancellationToken)
    {
        Events.Add(sessionEvent);
        if (OnEvent is not null) await OnEvent(sessionEvent);
    }
}

internal sealed class CountingMount : IMountPositioningService
{
    public bool IsConnected => true;
    public int EnsureCalls { get; private set; }
    public int RestoreCalls { get; private set; }
    public Task EnsureSafePointingAsync(MountPointingRequest request, CancellationToken cancellationToken = default) { EnsureCalls++; return Task.CompletedTask; }
    public Task RestoreIfRequestedAsync(CancellationToken cancellationToken = default) { RestoreCalls++; return Task.CompletedTask; }
}
