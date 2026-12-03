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

        foreach (var property in new[] { "FlatsRequired", "FlatsAccepted", "FlatsRemaining", "CurrentFilter", "ProgressText" })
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
        assemblyInfo.Should().Contain("https://github.com/grm/nina.plugin.skyflat-campaign-manager");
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

        foreach (var relativePath in new[]
        {
            Path.Combine("src", "SkyFlatCampaignManager", "Sequencer", "Containers", "SkyFlatCampaignContainer.cs"),
            Path.Combine("src", "SkyFlatCampaignManager", "Sequencer", "Instructions", "RunSkyFlatCampaignInstruction.cs")
        })
        {
            var source = File.ReadAllText(Path.Combine(root!, relativePath));
            source.Should().Contain("progress?.Report(new ApplicationStatus { Status = string.Empty })");
            source.Should().Contain("_applicationStatusMediator.StatusUpdate(new ApplicationStatus { Source = PluginIdentity.ShortName, Status = string.Empty })");
            source.Should().Contain("statusActive = false");
        }
    }


}
