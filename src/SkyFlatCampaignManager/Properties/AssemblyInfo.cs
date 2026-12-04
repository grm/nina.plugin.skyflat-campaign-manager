using System.Reflection;
using System.Runtime.InteropServices;
using SkyFlatCampaignManager.Core;

[assembly: Guid("60fa0ecc-a71d-49a9-9890-274d3d5ff1d8")]
[assembly: AssemblyVersion("0.0.12.0")]
[assembly: AssemblyFileVersion("0.0.12.0")]
[assembly: AssemblyTitle("Sky Flat Campaign Manager")]
[assembly: AssemblyDescription("Automates evening and morning sky-flat campaigns using N.I.N.A.'s Twilight Sky Flats, validation before save, persistent progress, per-filter exposure control, and Advanced Sequencer integration.")]
[assembly: AssemblyCompany("Jérémie Klein (@grm)")]
[assembly: AssemblyProduct("Sky Flat Campaign Manager")]
[assembly: AssemblyCopyright("Copyright © 2026 Jérémie Klein and contributors")]
[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.9001")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "https://github.com/grm/sky-flat-campaign-manager")]
[assembly: AssemblyMetadata("Homepage", "https://github.com/grm/sky-flat-campaign-manager")]
[assembly: AssemblyMetadata("Tags", "Flats,Sky Flats,Sequencer,Automation,Calibration,Twilight")]
[assembly: AssemblyMetadata("ChangelogURL", "https://github.com/grm/sky-flat-campaign-manager/blob/main/CHANGELOG.md")]
[assembly: AssemblyMetadata("FeaturedImageURL", "https://raw.githubusercontent.com/grm/sky-flat-campaign-manager/main/docs/images/options-page.png")]
[assembly: AssemblyMetadata("ScreenshotURL", "https://raw.githubusercontent.com/grm/sky-flat-campaign-manager/main/docs/images/container-events.png")]
[assembly: AssemblyMetadata("AltScreenshotURL", "https://raw.githubusercontent.com/grm/sky-flat-campaign-manager/main/docs/images/container-advanced.png")]
[assembly: AssemblyMetadata("LongDescription", @"Sky Flat Campaign Manager (SFCM) automates sky-flat acquisition in N.I.N.A. for observatories that do not use a flat panel.

## Highlights
* Runs evening and morning sky-flat campaigns from the Advanced Sequencer.
* Uses N.I.N.A.'s own Twilight Sky Flats instruction for exposure search and twilight compensation, one batch per filter.
* Validates every frame before it is saved (central-ROI median within target and tolerance, saturation, filter/gain/offset); rejected frames are never written.
* Counts a flat only after N.I.N.A. confirms the file was written, and tracks validated flats per filter across sessions; incomplete filters resume automatically.
* Supports per-filter target count, minimum count, histogram target/tolerance, gain, offset, binning, readout mode, exposure limits, evening/morning manual order, and priority.
* Explicit filter order: strict Manual or Priority order, or adaptive strategies.
* Waits for the usable twilight window when started early, stops when it closes, and skips cleanly when the evening session starts too late.
* SQM/weather SkyQuality is optional and never blocks flats.
* Provides blocking lifecycle event containers for notifications, scripts, Ground Station, or other NINA instructions.
* Persists campaign state after every validated flat so an interrupted session can continue later.

## Advanced Sequencer
The recommended entry point is **Sky Flat Campaign Container**. It evaluates whether flats are required, manages the twilight window, performs the flat run, and returns control to the surrounding sequence when complete or when the usable window has closed.

## Project links
* [Source code](https://github.com/grm/sky-flat-campaign-manager)
* [Releases](https://github.com/grm/sky-flat-campaign-manager/releases)
* [Change log](https://github.com/grm/sky-flat-campaign-manager/blob/main/CHANGELOG.md)
* [Issues / support](https://github.com/grm/sky-flat-campaign-manager/issues)

Licensed under the [Mozilla Public License 2.0](https://www.mozilla.org/MPL/2.0/).")]
[assembly: ComVisible(false)]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
