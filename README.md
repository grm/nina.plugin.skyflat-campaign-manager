# Sky Flat Campaign Manager

[![CI](https://github.com/grm/sky-flat-campaign-manager/actions/workflows/ci.yml/badge.svg)](https://github.com/grm/sky-flat-campaign-manager/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/grm/sky-flat-campaign-manager)](https://github.com/grm/sky-flat-campaign-manager/releases/latest)
[![License: MPL-2.0](https://img.shields.io/badge/license-MPL--2.0-blue.svg)](LICENSE.txt)
[![N.I.N.A. 3.2+](https://img.shields.io/badge/N.I.N.A.-3.2%2B-4C8BF5)](https://nighttime-imaging.eu/)

**Automated evening and morning sky-flat campaigns for N.I.N.A., without a flat panel.**

Sky Flat Campaign Manager (SFCM) turns twilight flats into a persistent, unattended, multi-day campaign. It decides when the sky is usable, chooses the next filter, runs N.I.N.A.'s own **Twilight Sky Flats** instruction for it, validates every frame *before* NINA writes it, and resumes unfinished filters on later evenings or mornings.

Exposure search and twilight exposure compensation are N.I.N.A.'s. SFCM adds what the native instruction does not have: a campaign with per-filter targets that survives restarts, a direction-aware twilight window, filter ordering, a median + saturation check before save, and a counter that only advances when NINA confirms a validated file was written. Exposure-search probes and rejected frames are never saved; queued-but-unwritten saves are never counted.

**SQM / weather SkyQuality is optional.** Camera histogram/ADU measurement remains authoritative.

**Author:** Jérémie Klein ([@grm](https://github.com/grm))  
**Repository:** [github.com/grm/sky-flat-campaign-manager](https://github.com/grm/sky-flat-campaign-manager)  
**Download:** [Latest release](https://github.com/grm/sky-flat-campaign-manager/releases/latest) · **Support:** [GitHub Issues](https://github.com/grm/sky-flat-campaign-manager/issues) · **Changelog:** [CHANGELOG.md](CHANGELOG.md)

## What SFCM does

- Runs from a single **Sky Flat Campaign Container** in NINA Advanced Sequencer.
- Persists per-filter progress across nights and resumes exactly where it stopped.
- Supports evening and morning twilight with direction-aware astronomical windows.
- Acquires with NINA 3.2's native **Twilight Sky Flats** (exposure search, twilight compensation, dithering), one batch per filter.
- Validates each frame before save (ROI **median** within target ± tolerance, saturated pixels under the limit, expected filter/gain/offset) and counts it only after NINA reports the file written.
- Supports per-filter target count, minimum usable count, histogram target/tolerance, gain, offset, binning, readout mode, exposure bounds, manual evening/morning order, and priority.
- Explicit **Filter order** choice in the sequencer. **Manual** strictly follows the evening or morning order and is never replaced by another strategy.
- Shows validated / target / minimum / remaining per filter in the container and on the options page.
- Can wait when started too early and can **skip a late evening start** to protect science imaging time.
- Exposes blocking lifecycle hooks for Ground Station, Discord notifications, scripts, or any other NINA instruction.
- Works without an SQM; an optional SkyQuality reading is only recorded with each saved flat.
- Includes diagnostics, campaign reset/invalidate, and reusable sequencer conditions.

## Quick start

1. Download the latest `SkyFlatCampaignManager-<version>.zip` from [GitHub Releases](https://github.com/grm/sky-flat-campaign-manager/releases/latest).
2. Extract it to `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Sky Flat Campaign Manager\`.
3. Restart NINA and enable **Sky Flat Campaign Manager** in Plugins.
4. Configure your filters in the plugin options page.
5. Add **Sky Flat Campaign Container** to the Advanced Sequencer, choose `Evening` or `Morning`, and enable **Wait for sky**.

## Compatible NINA versions

- **NINA 3.2.x** (`MinimumApplicationVersion` / NuGet `NINA.Plugin` **3.2.0.9001**)
- Target framework: `net8.0-windows7.0`

## Features

- Advanced Sequencer **Sky Flat Campaign Container** with blocking custom event hooks
- Conditions: **Sky Flat Campaign Required**, **Sky Flat Window Available**
- **Reset / Invalidate** campaign instruction
- Conditions: **Sky Flats Remaining**
- **Diagnostic** instruction (connections, bit depth, SQM, paths, sun altitude, campaign progress, optional unsaved test image measured like the save gate)
- Filter-order strategies: Manual, User priority (strict); Adaptive, Recommended morning/evening, Highest exposure, Lowest exposure, Closest to optimal sun altitude (flexible)
- Atomic JSON campaign state with schema versioning and a ledger of saved flat files
- Optional SQM reading via weather `SkyQuality`

## Screenshots

### Plugin options

Configure campaign defaults and per-filter targets, histogram goals, gain/offset/binning, exposure limits, evening/morning order, and priority.

![Sky Flat Campaign Manager options](docs/images/options-page.png)

### Advanced Sequencer container and lifecycle events

The **Sky Flat Campaign Container** evaluates campaign state itself and exposes blocking lifecycle hooks for notifications, scripts, Ground Station, or any other NINA instruction.

![Sky Flat Campaign Container event hooks](docs/images/container-events.png)

### Campaign and twilight controls

Configure pointing/tracking, retry timing, failsafe behavior, and the late-evening start guard that can hand control back to science imaging when twilight is already too advanced.

![Sky Flat Campaign Container advanced settings](docs/images/container-advanced.png)

## Installation

### From GitHub Releases

1. Download `SkyFlatCampaignManager-<version>.zip`
2. Extract into `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Sky Flat Campaign Manager\`
3. Restart NINA → Plugins → enable **Sky Flat Campaign Manager**

### From GitHub Actions (CI artifact)

1. Open the successful CI run
2. Download artifact `SkyFlatCampaignManager-<run>-<commit>`
3. Install as above

### Manual build (Windows)

```powershell
dotnet build SkyFlatCampaignManager.sln -c Release
./scripts/package-plugin.ps1 -Version 1.0.0.0
```

## Configuration

Plugin options page (Plugins tab):

- Enable / detailed logging
- Campaign name, validity days, auto-restart when expired
- State directory (default `%LOCALAPPDATA%\NINA\SFCM`)
- Default target count / target histogram level (%) / tolerance (% of target)
- Sun safety separation degrees
- **Twilight window**: evening and morning Sun-altitude Min/Max (default −12° / −1°, limited to −20…+10, a reversed pair is swapped)

Per-filter grid: on/off, target count, minimum acceptable count, **target histogram level (%)** and **tolerance (% of target)**, gain/offset (`-1` = camera default), binning, readout mode (`-1` leaves the camera mode unchanged; otherwise applied for that filter's flats and restored afterwards), min/max exposure, evening/morning order, priority.

**Campaign progress** table (options page and container): validated flats, target, minimum, remaining, frames rejected before save, status.

### Filter order

Chosen on the sequencer item (**Filter order**); the description of the selected strategy is shown below it.

| Strategy | Behaviour |
|---|---|
| **Manual** (default for new items) | `Eve#` at dusk, `Morn#` at dawn, lowest first; resumes in the same order. **Strict:** if the sky is not ready yet for the next filter, SFCM waits for it rather than jumping ahead. A filter is skipped only when it is complete, when twilight has passed its exposure range for this session, or after repeated rejections/errors. |
| **User priority** | `Prio` column, same strict rules. |
| **Adaptive** | Filter whose last validated exposure is closest to the limit twilight pushes it toward (evening max, morning min). If one filter is not ready, the next ready one is used. |
| **Recommended morning/evening** | Evening: longest last validated exposure first. Morning: shortest first. |
| **Highest / Lowest exposure first** | By last validated exposure, evening and morning. |
| **Closest to optimal window** | Filter whose last validated flat was taken at the sun altitude nearest to now. |

Learned strategies put filters without history last, in manual order. Existing sequences keep the strategy they saved — sequences created before this version were saved with **Adaptive** (the old hidden default); select **Manual** to use `Eve#`/`Morn#`.

Filter lists come from the **active NINA profile filter wheel** — LRGBSHO is not assumed.

## Brightness / histogram model

The acceptance target is a **normalized histogram level** — a percentage of full scale (0–100%), not a raw ADU number:

- **Target histogram level**: e.g. 40% of full scale
- **Tolerance**: a percentage *of the target* (NINA-style), e.g. ±10% of a 40% target accepts 36–44% of full scale
- Full scale is `2^BitDepth − 1` of the captured image (12-bit/4095, 14-bit/16383, 16-bit/65535…), never assumed; an unknown bit depth rejects the frame
- NINA's Twilight Sky Flats uses target and tolerance on the full-frame **mean** to search the exposure and pick candidate frames; SFCM then accepts only if the central-ROI **median** is within the same tolerance and the saturated fraction is under 1%
- Saved files carry `SFCMVAL=T`, `SFCMADU`, `SFCMHISF`, `SFCMSAT`, `SFCMCAMP`, `SFCMMODE`, `SFCMVER` FITS keywords

Existing `TargetAdu`/`AduTolerance` filter configurations are migrated automatically to the normalized fields the first time they're loaded — no manual action needed, and in-progress campaign counts are never reset by this migration. See [`CHANGELOG.md`](CHANGELOG.md) for the exact migration formula.

## Astronomical window behaviour

The sun altitude is classified relative to the resolved Morning/Evening mode as **TooEarly**, **Open**, or **TooLate**:

| Mode | TooEarly (may wait) | Open (flats run) | TooLate (stop immediately, never wait) |
|------|----------------------|-------------------|------------------------------------------|
| Evening | altitude > max | min ≤ altitude ≤ max | altitude < min |
| Morning | altitude < min | min ≤ altitude ≤ max | altitude > max |

`TooLate` is a normal closed-twilight outcome, not a fault — the runner stops immediately regardless of **Allow wait for sky**, because the sun keeps moving in the same direction and the window cannot reopen this session.

For **Evening** sessions there is also a configurable soft latest-start cutoff (default **Sun altitude -10°**). If SFCM first starts after that altitude, it skips the flat run before any mount movement and returns control to the NINA sequence so science imaging is not delayed for a nearly-finished twilight. Disable **Skip late evening start** to use every remaining minute up to the hard window minimum (default -12°, set on the options page). The soft cutoff is checked only at session start; a campaign already running may continue to the hard window limit.

Morning sessions intentionally have no equivalent soft cutoff: there is no science-imaging block to protect after dawn, so SFCM uses every remaining usable minute until the hard morning limit (default Sun altitude -1°, set on the options page).

Both windows' Min/Max are configurable on the plugin options page (**Twilight window**). Changing them is also the easiest way to rehearse the wait / run / stop behaviour with NINA's simulators at any time of day.

## Advanced Sequencer examples

The preferred setup is now a single **Sky Flat Campaign Container**. It evaluates campaign
state itself: if all flats are current it fires **Campaign Not Required / Skip** and returns;
otherwise it fires **Campaign Required** with the live number of missing flats and starts the
campaign. An outer IF/loop is therefore optional.

Custom event containers are blocking and run sequentially before SFCM continues:

- Campaign Required / Campaign Not Required (Skip)
- Before Wait / After Wait (one pair per continuous wait episode, not per retry)
- Before Filter / After Filter Complete
- Campaign Completed / Session Incomplete / Error

Each event has an optional message template. Available placeholders include `{remaining}`,
`{required}`, `{accepted}`, `{filter}`, `{filterRemaining}`, `{mode}`, `{exposure}`,
`{adu}`, `{histogram}`, `{sunAltitude}`, `{waitReason}`, `{stopReason}`, and
`{duration}`. Leave the template blank for SFCM's contextual default.

For **Ground Station on NINA 3.2**, drop a Ground Station notification instruction into an event
container and set its message to <code>&#36;&#36;INSTRUCTION_SET&#36;&#36;</code>. Immediately before the event runs, SFCM
sets the event-container name to the fully resolved message, so Ground Station can send live SFCM
values without SFCM depending on Ground Station.

### Evening

1. Add **Sky Flat Campaign Container**
2. Mode=`Evening`, Wait for sky=true
3. Optionally add Ground Station messages to the event containers
4. Continue with night imaging when the container returns (complete or partial success)

### Morning

1. Add **Sky Flat Campaign Container**
2. Mode=`Morning`, Wait for sky=true
3. SFCM may start early and waits for the usable twilight window

The former **Run Sky Flat Campaign** instruction has been removed. A sequence that still contains it loads with an "unknown item" in its place: replace it with a **Sky Flat Campaign Container** (same campaign key, same settings).

### Multi-day

Leave the instruction in both dusk and dawn sequences. Incomplete filters resume automatically from JSON state.

### After optical work

Insert **Reset or Invalidate Sky Flat Campaign** with Action=`Invalidate` and a reason.

## Without SQM

Leave **Use SQM** unchecked. Everything is decided from camera frames.

## With SQM

Enable **Use SQM**. The weather device's `SkyQuality` is read when a flat is saved and stored in the campaign ledger. It never influences exposure or acceptance, and a missing or disconnected SQM never blocks or fails flats.

## Where flats are saved

NINA writes SFCM's flats with its normal save pipeline: profile **image file path** + the **FLAT file pattern** (Options › Imaging). SFCM adds three tokens to NINA's pattern editor:

| Token | Example | Meaning |
|---|---|---|
| `$$SFCMCAMPAIGN$$` | `2026-12-04-default` | Campaign id — changes only when a new campaign starts (expiry, invalidation, reset); identical across evenings and mornings |
| `$$SFCMKEY$$` | `default` | Campaign key |
| `$$SFCMMODE$$` | `Evening` / `Morning` | Twilight |

Example FLAT pattern, one folder per campaign and filter: `SkyFlats\$$SFCMCAMPAIGN$$\$$FILTER$$\$$DATETIME$$_$$SFCMMODE$$_$$EXPOSURETIME$$s`. Images that are not SFCM flats (flat wizard, panel, other plugins) get `NoCampaign`, so the pattern never produces a literal `$$…$$` folder. Values come from the FITS keywords SFCM writes on each validated flat (`SFCMCAMP`, `SFCMKEY`, `SFCMMODE`, `SFCMVAL=T`); the campaign JSON (`savedFlats`) also lists every validated file path.

## How acquisition works

For each filter SFCM builds NINA's **Twilight Sky Flats** instruction with the filter's settings and the number of flats still missing, and gives it an SFCM save mediator:

1. NINA searches the exposure and captures. Frames whose mean is out of tolerance are never offered for saving (NINA behaviour).
2. Each frame NINA wants to save goes to SFCM first. Median, saturation and filter/gain/offset are checked on the raw image. **Rejected → not written.** Accepted → handed to NINA's normal save queue (file pattern, history, other plugins unchanged).
3. When NINA reports the file **written**, SFCM records it in the campaign ledger and increments the filter's validated count, in one atomic save. A failed or still-queued save is not counted; the same file is never counted twice.
4. The twilight window is checked every 5 s while NINA runs; when it closes, NINA's instruction is cancelled and the session stops cleanly.

### Pre-check (optional, on by default)

NINA's exposure search can take up to ~20 frames, close to the filter's maximum exposure when the sky is already too dark. With **Pre-check sky** (container → Advanced), SFCM first takes 1–2 unsaved probe exposures with the filter's settings, the first at the filter's **minimum** exposure:

- brighter than the tolerance at the minimum → certainly too bright: NINA's search is skipped (evening: retry later; morning: filter done for the session);
- too dark, and even the extrapolated exposure exceeds the maximum → certainly too dark: skipped (evening: filter done; morning: retry later);
- after two dark probes: if the level did not rise with the longer exposure, or the slope between the two probes (bias-free) needs more than 1.5 × the maximum to reach the lower tolerance bound → too dark;
- otherwise → NINA's Twilight Sky Flats runs normally.

The extrapolation ignores the sensor bias, which can only **underestimate** the exposure needed for a dark frame (and overestimate it for a bright one), so a filter is never skipped by mistake; doubtful cases are left to NINA. Probes are never saved nor counted. This is the only acquisition SFCM performs itself.

### Limits imposed by NINA 3.2's API

- NINA cannot be told to reject a frame from its own save events, so SFCM provides the save mediator itself (public constructor parameter of `SkyFlat`).
- NINA's loop counter is not a saved-file count in 3.2.0.9001 (it advances before each capture and on an early stop); SFCM ignores it.
- NINA chooses candidate frames on the **mean**; a frame SFCM rejects on the median or saturation costs one exposure, and the missing flats are taken in a new NINA batch (new exposure search).
- NINA's exposure search always starts from scratch (it cannot be seeded with the previous exposure), so every batch and every retry after "sky not ready yet" begins with a short series of unsaved search frames. Retries are spaced by **Retry wait min/max** (minimum 10 s).
- When NINA stops a batch it does not report which limit was hit; SFCM infers it from the last measured mean, or from the twilight direction.
- A file whose save confirmation arrives more than 6 minutes after the session ended, or while NINA is being killed, is on disk but not counted (never the reverse).
- Dry-run and simulation modes were removed: acquisition is NINA's own instruction. Use NINA's camera/filter wheel/mount simulators to rehearse a sequence, and the **Diagnostic** instruction to check configuration and progress.

## Limits

- Full plugin build requires Windows (WPF)
- Pointing near the Sun is refused by a configurable angular safety limit
- Acceptance uses the central-ROI median and saturation fraction, not star detection
- Rotator angle is not managed
- Official NINA plugin repository listing is a separate publish step (ZIP/manifest ready)

## Recovery

- State files: `%LOCALAPPDATA%\NINA\SFCM\*.campaign.json` (+ `.bak`)
- Corrupted JSON falls back to `.bak`
- Use diagnostic instruction to verify camera/path/sun
- Use reset instruction to clear a filter or force a new campaign
- Campaign files from SFCM ≤ 0.0.11 (schema 1) are migrated on load without changing counts; after the first save they are schema 2 and older SFCM versions refuse them (restore the `.bak` to downgrade)

## Docs

- [Investigation](docs/INVESTIGATION.md)
- [Architecture](ARCHITECTURE.md)
- [Development](DEVELOPMENT.md)
- [Contributing](CONTRIBUTING.md)
- [Security](SECURITY.md)
- [Agents](AGENTS.md)

## License

MPL-2.0
