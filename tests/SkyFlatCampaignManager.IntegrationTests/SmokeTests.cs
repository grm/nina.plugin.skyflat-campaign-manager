using System.IO;
using FluentAssertions;
using SkyFlatCampaignManager.Core;
using NINA.Plugin.SkyFlatCampaignManager.Sequencer.Containers;
using Xunit;

namespace SkyFlatCampaignManager.IntegrationTests;

public class SmokeTests
{
    [Fact]
    public void Plugin_identity_is_centralized()
    {
        PluginIdentity.DisplayName.Should().Be("Sky Flat Campaign Manager");
        PluginIdentity.PluginGuid.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Sky_flat_event_container_clone_preserves_event_and_template_without_parent()
    {
        var source = new SkyFlatEventContainer
        {
            EventType = SkyFlatEventType.CampaignRequired,
            MessageTemplate = "Starting {remaining} flats"
        };

        var clone = (SkyFlatEventContainer)source.Clone();

        clone.EventType.Should().Be(SkyFlatEventType.CampaignRequired);
        clone.MessageTemplate.Should().Be("Starting {remaining} flats");
        clone.Items.Should().BeEmpty();
    }

    [Fact]
    public void Campaign_container_read_only_status_bindings_are_one_way()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? xamlPath = null;
        while (dir is not null && xamlPath is null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SkyFlatCampaignManager", "Sequencer", "SequencerTemplates.xaml");
            if (File.Exists(candidate)) xamlPath = candidate;
            dir = dir.Parent;
        }

        xamlPath.Should().NotBeNull("the integration test should be running from a repository checkout");
        var xaml = File.ReadAllText(xamlPath!);

        foreach (var property in new[] { "FlatsRequired", "FlatsAccepted", "FlatsRemaining", "CurrentFilter", "ProgressText", "FilterStrategyDescription", "FilterProgressRows" })
        {
            xaml.Should().Contain($"{{Binding {property}, Mode=OneWay}}",
                $"'{property}' is read-only and WPF must never attempt to write back to it");
            xaml.Should().NotContain($"{{Binding {property}}}",
                $"an implicit binding mode can become TwoWay for some WPF targets and crash the sequencer UI");
        }
    }

    [Fact]
    public void Plugin_metadata_points_to_the_real_repository_and_license_is_packaged()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? root = null;
        while (dir is not null && root is null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SkyFlatCampaignManager.sln"))) root = dir.FullName;
            dir = dir.Parent;
        }

        root.Should().NotBeNull("the integration test should be running from a repository checkout");

        var assemblyInfo = File.ReadAllText(Path.Combine(root!, "src", "SkyFlatCampaignManager", "Properties", "AssemblyInfo.cs"));
        assemblyInfo.Should().Contain("https://github.com/grm/sky-flat-campaign-manager");
        assemblyInfo.Should().NotContain("github.com/skyflatcampaignmanager/");
        assemblyInfo.Should().Contain("Jérémie Klein (@grm)");
        assemblyInfo.Should().Contain("[assembly: AssemblyMetadata(\"License\", \"MPL-2.0\")]");

        File.Exists(Path.Combine(root!, "LICENSE.txt")).Should().BeTrue();

        var packageScript = File.ReadAllText(Path.Combine(root!, "scripts", "package-plugin.ps1"));
        packageScript.Should().Contain("LICENSE.txt");
    }


    [Fact]
    public void Sequencer_instructions_clear_persistent_application_status_on_exit()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? root = null;
        while (dir is not null && root is null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SkyFlatCampaignManager.sln"))) root = dir.FullName;
            dir = dir.Parent;
        }

        root.Should().NotBeNull("the integration test should be running from a repository checkout");

        // The container runs through SkyFlatSessionHost.
        var host = File.ReadAllText(Path.Combine(root!, "src", "SkyFlatCampaignManager", "Services", "SkyFlatSessionHost.cs"));
        host.Should().Contain("progress?.Report(new ApplicationStatus { Status = string.Empty })");
        host.Should().Contain("nina.ApplicationStatus.StatusUpdate(new ApplicationStatus { Source = PluginIdentity.ShortName, Status = string.Empty })");
        host.Should().Contain("statusActive = false");

        File.ReadAllText(Path.Combine(root!, "src", "SkyFlatCampaignManager", "Sequencer", "Containers", "SkyFlatCampaignContainer.cs"))
            .Should().Contain("SkyFlatSessionHost.RunAsync(");
        File.Exists(Path.Combine(root!, "src", "SkyFlatCampaignManager", "Sequencer", "Instructions", "RunSkyFlatCampaignInstruction.cs"))
            .Should().BeFalse("the legacy Run Sky Flat Campaign instruction was removed in favour of the container");
    }

    [Fact]
    public void File_pattern_tokens_come_from_sfcm_headers_and_default_for_other_images()
    {
        var sfcm = new List<NINA.Image.ImageData.IGenericMetaDataHeader>
        {
            new NINA.Image.ImageData.StringMetaDataHeader("SFCMVAL", "T", ""),
            new NINA.Image.ImageData.StringMetaDataHeader("SFCMCAMP", "2026-12-04-default", ""),
            new NINA.Image.ImageData.StringMetaDataHeader("SFCMKEY", "obs/main", ""),
            new NINA.Image.ImageData.StringMetaDataHeader("SFCMMODE", "Evening", "")
        };
        NINA.Plugin.SkyFlatCampaignManager.Services.SfcmImagePatterns.ResolveValues(sfcm)
            .Should().Be(("2026-12-04-default", "obs_main", "Evening"), "values are made safe for folder names");

        var other = new List<NINA.Image.ImageData.IGenericMetaDataHeader>();
        NINA.Plugin.SkyFlatCampaignManager.Services.SfcmImagePatterns.ResolveValues(other)
            .Should().Be(("NoCampaign", "NoCampaign", "NoCampaign"));
        NINA.Plugin.SkyFlatCampaignManager.Services.SfcmImagePatterns.ResolveValues(null)
            .Campaign.Should().Be("NoCampaign");
    }

    [Fact]
    public void Status_bar_entry_is_short_and_structured()
    {
        var status = NINA.Plugin.SkyFlatCampaignManager.Services.SkyFlatSessionHost.StatusBar(new SkyFlatCampaignManager.Core.Campaigns.SkyFlatSessionProgress
        {
            State = SkyFlatCampaignManager.Core.Campaigns.SessionState.Acquiring,
            CurrentFilter = "L",
            Accepted = 12,
            Remaining = 18,
            FilterAccepted = 3,
            FilterTarget = 10,
            MeasuredHistogramFraction = 0.501,
            ExposureSeconds = 1.2,
            StatusMessage = "a very long explanatory sentence that must not reach the status bar"
        });

        status.Source.Should().Be(PluginIdentity.ShortName);
        status.Status.Should().Be("L · sky flats");
        (status.Progress, status.MaxProgress).Should().Be((12d, 30));
        status.ProgressType.Should().Be(NINA.Core.Model.ApplicationStatus.StatusProgressType.ValueOfMaxValue);
        (status.Status2, status.Progress2, status.MaxProgress2).Should().Be(("L", 3d, 10));
        status.Status3.Should().Be("50.1% · 1.2s");
        string.Concat(status.Status, status.Status2, status.Status3).Should().NotContain("sentence");
    }

    [Fact]
    public void Sky_flat_batches_use_the_native_nina_instruction_with_the_sfcm_save_gate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? root = null;
        while (dir is not null && root is null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SkyFlatCampaignManager.sln"))) root = dir.FullName;
            dir = dir.Parent;
        }

        root.Should().NotBeNull();
        var executor = File.ReadAllText(Path.Combine(root!, "src", "SkyFlatCampaignManager", "Adapters", "NinaSkyFlatBatchExecutor.cs"));
        executor.Should().Contain("new SkyFlat(");
        executor.Should().Contain("new GatedImageSaveMediator(");
        executor.Should().NotContain("CompletedIterations ", "NINA's loop counter must never drive the campaign count");
    }

    [Fact]
    public async Task Gated_save_mediator_drops_rejected_frames_and_never_shuts_down_nina()
    {
        var forwarded = 0;
        var inner = new RecordingSaveMediator(() => forwarded++);
        var gated = new NINA.Plugin.SkyFlatCampaignManager.Adapters.GatedImageSaveMediator(inner, _ => Task.FromResult(false));
        await gated.Enqueue(null!, null!, null!, CancellationToken.None);
        forwarded.Should().Be(0);

        var accepting = new NINA.Plugin.SkyFlatCampaignManager.Adapters.GatedImageSaveMediator(inner, _ => Task.FromResult(true));
        await accepting.Enqueue(null!, null!, null!, CancellationToken.None);
        forwarded.Should().Be(1);

        accepting.Shutdown();
        inner.ShutdownCalls.Should().Be(0);
    }

    private sealed class RecordingSaveMediator : NINA.WPF.Base.Interfaces.Mediator.IImageSaveMediator
    {
        private readonly Action _onEnqueue;
        public RecordingSaveMediator(Action onEnqueue) => _onEnqueue = onEnqueue;
        public int ShutdownCalls { get; private set; }
        public Task Enqueue(NINA.Image.Interfaces.IImageData imageData, Task<NINA.Image.Interfaces.IRenderedImage> prepareTask, IProgress<NINA.Core.Model.ApplicationStatus> progress, CancellationToken token)
        {
            _onEnqueue();
            return Task.CompletedTask;
        }
#pragma warning disable CS0067
        public event Func<object, NINA.WPF.Base.Interfaces.Mediator.BeforeImageSavedEventArgs, Task>? BeforeImageSaved;
        public event Func<object, NINA.WPF.Base.Interfaces.Mediator.BeforeFinalizeImageSavedEventArgs, Task>? BeforeFinalizeImageSaved;
        public event EventHandler<NINA.WPF.Base.Interfaces.Mediator.ImageSavedEventArgs>? ImageSaved;
#pragma warning restore CS0067
        public void Shutdown() => ShutdownCalls++;
        public void RegisterHandler(NINA.WPF.Base.Interfaces.ViewModel.IImageSaveController handler) { }
    }
}
