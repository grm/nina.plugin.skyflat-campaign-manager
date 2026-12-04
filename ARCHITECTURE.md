# Architecture

## Projects

| Project | TFM | Role |
|---------|-----|------|
| `SkyFlatCampaignManager.Core` | `net8.0` | Domain: campaigns + ledger, validation, filter order, session runner (no NINA/WPF) |
| `SkyFlatCampaignManager` | `net8.0-windows7.0` | NINA MEF plugin: native Sky Flats adapter, save gate, sequencer entities, WPF |
| `*.UnitTests` | `net8.0` | Domain tests with a fake Sky Flats executor (no hardware) |
| `*.IntegrationTests` | `net8.0-windows7.0` | Smoke tests against the plugin assembly / XAML |

## Who does what

```
Sky Flat Campaign Container (MEF)
        │  SkyFlatSessionHost (request, status bar, cleanup)
        ▼
SkyFlatSessionRunner (Core)                        ← campaign, window, order, waits, events
        │ one batch per filter
        ▼
ISkyFlatBatchExecutor ── NinaSkyFlatBatchExecutor  ← builds NINA's native SkyFlat
        │                          │
        │        SkyFlat(..., GatedImageSaveMediator, ...)   NINA: exposure search, twilight
        │                          │ Enqueue(frame)          compensation, capture, filter, dither
        ▼                          ▼
FlatFrameTracker / FlatBatchGate (Core)  ← ROI median, saturation, filter/gain/offset BEFORE save
        │ accepted → forwarded to NINA's real IImageSaveMediator
        ▼
IImageSaveMediator.ImageSaved (file written) → CampaignService.RecordSavedFlatAsync (ledger + count)
```

| Responsibility | Owner |
|---|---|
| Exposure search, ADU/twilight compensation (`SkyFlatExposureDetermination`), capture, filter switch, dither | NINA `SkyFlat` |
| Mean-ADU tolerance check deciding which frames NINA *wants* to save | NINA `SkyFlat` (`HistogramMath`) |
| ROI median, saturated fraction, filter/gain/offset check, *veto* before save | SFCM `FlatFrameValidator` via `GatedImageSaveMediator` |
| Writing the file | NINA image save queue |
| Counting a flat (only after the file exists), dedup, persistence | SFCM `FlatFrameTracker` + `CampaignService` |
| Sun window, late-evening skip, waits, filter order, stop/resume, events | SFCM `SkyFlatSessionRunner` |
| Readout mode per filter (set before the batch, restored after) | SFCM adapter → `ICameraMediator.SetReadoutModeForNormalImages` |
| Mount pointing + sun separation guard | SFCM `NinaMountPositioningService` |
| File-pattern tokens `$$SFCMCAMPAIGN$$` / `$$SFCMKEY$$` / `$$SFCMMODE$$` (values read from the SFCM FITS keywords of each image; `NoCampaign` otherwise) | SFCM `SfcmImagePatterns` (`BeforeFinalizeImageSaved` + `AddImagePattern`, `IOptionsVM.AddImagePattern`) |
| Optional pre-check (≤ 2 unsaved probes, never saved) to skip a pointless NINA exposure search | SFCM `SkyPreCheck` + `NinaSkyFlatBatchExecutor.ProbeAsync` (`IImagingMediator.CaptureImage`) |

## Native Twilight Sky Flats (NINA 3.2) — what it guarantees and what it does not

Verified at tag `Version-3.2` (`2393eae`, = NuGet `NINA.Plugin` 3.2.0.9001), `NINA.Sequencer/SequenceItem/FlatDevice/SkyFlat.cs`:

- **Exposure determination.** Binary/linear search between `MinExposure` and `MaxExposure` on the **mean** of the full frame (`HistogramMath.GetExposureAduState`, tolerance = fraction of target). Search frames outside tolerance are **not** saved. The first in-tolerance frame **is** saved and is part of the requested count.
- **Acquisition loop.** Next exposure from `SkyFlatExposureDetermination` (ADU-history exponential fit, Tyson & Gal fallback when non-linear). A frame outside tolerance triggers a new search. **In 3.2.0.9001 `LoopCondition.CompletedIterations` is incremented before each capture**, and a predicted exposure outside `[Min, Max]` makes the loop `break` and `Execute` return *successfully* with fewer frames. Later 3.2.x builds throw instead. SFCM never uses that counter.
- **Saving.** `IImageSaveMediator.Enqueue` only queues the image. `ImageSaveController` raises `ImageSaved` only after `SaveToDisk` returned a path; write failures/timeouts are logged and never raise it.
- **No veto hook.** `BeforeImageSaved` / `BeforeFinalizeImageSaved` have no cancel flag (throwing would abort through NINA's error path with a user notification — not used).
- **No median, no saturation check, no per-frame callback** to the caller.

### How SFCM keeps pre-save validation with the native engine

`SkyFlat`'s public importing constructor takes an `IImageSaveMediator`. `NinaSkyFlatBatchExecutor` constructs `SkyFlat` itself and passes `GatedImageSaveMediator`, which:

1. computes ROI statistics on the raw buffer (`IImageData.Data.FlatArray`, full scale from `IImageData.Properties.BitDepth`);
2. asks `FlatBatchGate.EvaluateAsync` (Core) — median within target ± tolerance, saturated fraction ≤ limit, filter/gain/offset from the image metadata, and "this batch has not already forwarded every remaining flat";
3. **accepted** → adds FITS keywords (`SFCMVAL=T`, `SFCMCAMP`, `SFCMVER`, `SFCMMODE`, `SFCMADU`, `SFCMHISF`, `SFCMSAT`) and forwards to NINA's real mediator; **rejected** → returns without forwarding: nothing is written.

The frame stays *pending* until NINA's real `ImageSaved` arrives for the same `ImageMetaData` instance; only then `CampaignService.RecordSavedFlatAsync` adds the ledger entry and increments `FilterProgress.Accepted`, in one atomic save, idempotent per path.

### Consequences (documented limits)

- NINA decides *candidate* frames on the full-frame **mean**; SFCM accepts on the ROI **median**. A frame whose median is outside tolerance while its mean is inside is rejected by SFCM and NINA moves on (its loop counts it). The runner starts a new batch for the remaining flats, which costs a new NINA exposure search.
- NINA's search can only be steered through `MinExposure`/`MaxExposure`; it cannot be seeded with the previous exposure. Each batch (and each retry after "sky not ready yet") starts with a fresh search (≈ up to 20 short exposures, never saved).
- When NINA stops a batch it does not say which bound was crossed. SFCM uses the last measured mean (`SkyFlat.DeterminedHistogramADU`) when it is outside tolerance, otherwise the twilight direction (evening exposures grow → too dark; morning → too bright).
- A file written by NINA whose `ImageSaved` arrives after SFCM stopped listening (session end + 6 min) is on disk but **not** counted (undercount, never overcount). Same if NINA is killed between the write and the ledger save.
- Validated frames refused because the batch already forwarded every remaining flat are not written.

## Session flow

1. Requirement (`CampaignService.EvaluateRequirementAsync`): not required → `CampaignNotRequired`, return.
2. Preflight on the start altitude: `TooLate` → `SessionIncomplete` + return (no mount, no `CampaignRequired`); evening with **Skip late evening start** and sun below the soft cutoff → `EveningStartTooLate`.
3. `CampaignRequired`, `GetOrCreate` (resume or new), camera/filter wheel connected, mount pointing.
4. Loop: max duration → stop; complete → `CampaignCompleted`; window `TooLate` → stop; `TooEarly` → wait (`BeforeWait` once per episode) or stop if waiting is disabled.
5. Order runnable filters (`FilterOrdering`), pick the next ready one (strict strategies: only the head), `BeforeFilter`; with `PreCheckSky`, take ≤ 2 unsaved probes (`ISkyFlatBatchExecutor.ProbeAsync`, first at the filter minimum) and let `SkyPreCheck` skip NINA's search when the sky is certainly too bright/too dark (bias makes the linear extrapolation conservative); otherwise run one native batch for the filter's remaining count while a monitor cancels it if the window closes or max duration is reached.
6. Wait up to 60 s for NINA save confirmations, reload the campaign, `AfterFilter` when the filter reached its target.
7. Batch outcome: complete → next; NINA stopped early → `TwilightSkyRules`: can improve by waiting (evening too bright / morning too dark) → retry after `MinProbeWait…MaxProbeWait` (≥ 10 s, scaled by distance); otherwise the filter is done for this session. Repeated SFCM rejections (`MaxRejectedAttemptsPerFilter` in a row), no confirmed save, or an error (`OnFilterError=ContinueNextFilter`) also end the filter for the session.

## Filter order (`FilterOrdering`)

Pure function of configuration + persisted state, so the order is identical after a pause, a NINA restart, or the next twilight.

| Strategy | Order | Strict |
|---|---|---|
| `Manual` | `Eve#` at dusk, `Morn#` at dawn (ties: filter-wheel order) | yes |
| `UserPriority` | `Prio` | yes |
| `Adaptive` | last validated exposure closest to the bound twilight pushes it toward (evening max, morning min) | no |
| `RecommendedMorningEvening` | evening longest last exposure first, morning shortest first | no |
| `HighestExposureFirst` / `LowestExposureFirst` | by last validated exposure | no |
| `ClosestToOptimalWindow` | last validated sun altitude closest to now | no |

Learned strategies put filters without history last, in manual order. **Strict** means: if the sky is not ready yet for the head filter, the runner waits for it (bounded by `MaxWaitMinutes`) instead of jumping ahead. A strict order skips a filter only when it is complete, when twilight has definitively passed its range this session, or when it was ended for repeated rejections/errors/unconfirmed saves.

## Direction-aware astronomical window

`IAstronomicalWindowService.Evaluate(mode, sunAltitude, window)` → `TooEarly` / `Open` / `TooLate` relative to the resolved Morning/Evening mode. Waiting is only meaningful for `TooEarly`; `TooLate` is a normal end of twilight and stops immediately (`EveningSkyTooDark` / `MorningSkyTooBright`). The same check runs every 5 s *during* a native batch and cancels it when the window closes. `MaxWaitMinutes` is per continuous wait reason (`WaitTracker`). Window bounds come from the options page (`EveningWindow*` / `MorningWindow*` settings → `AstronomicalWindowOptions.Create`, clamped to −20…+10° and swapped if reversed); the Latest-evening-start cutoff is clamped inside the evening window.

## Histogram model

Targets are `TargetHistogramFraction` (0–1 of full scale) and `TargetToleranceFraction` (fraction **of the target**, same meaning as NINA's `HistogramTolerancePercentage`). Both are passed to NINA and re-checked by SFCM on the ROI median. Full scale is always `2^BitDepth − 1` of the captured image; `RobustImageStatisticsCalculator` rejects an unknown bit depth instead of guessing. Legacy `TargetAdu`/`AduTolerance` are read only to migrate schema-1 filter configuration (`LegacyMigrationMaxAdu` = 65535 for that migration only) and are no longer written.

## Persistence and migration

- Campaign JSON (`<key>.campaign.json`, temp + `File.Replace` + `.bak`, UTC). Schema 2 adds `campaignKey` and the `savedFlats` ledger (path, filter, mode, exposure, median/mean/saturation, gain/offset, sun altitude, optional SQM, `countedTowardTarget`). Schema 1 files load with their counts unchanged and an empty ledger; they are written as schema 2 at the next save (an older plugin will then refuse the file — restore `.bak` to downgrade).
- All read-modify-write operations on a campaign run under a process-wide per-key lock, because NINA confirms saves on its own background task.
- Filter configuration JSON (`filter-config.<profile>.json`, schema 2), merged with the active profile's filter wheel; new filters are seeded from NINA Flat Wizard settings.

## Partial success

Window closed, max duration, or every remaining filter done for the session → the sequencer item **succeeds**; the campaign stays `InProgress` for the next evening/morning. Cancellation returns cleanly after restoring the mount; already confirmed flats are persisted, late confirmations are still recorded for 6 minutes.

## NINA APIs used (verified at `Version-3.2`)

- `NINA.Sequencer.SequenceItem.FlatDevice.SkyFlat` (importing constructor, `GetSwitchFilterItem`, `GetExposureItem`, `GetIterations`, `MinExposure`, `MaxExposure`, `HistogramTargetPercentage`, `HistogramTolerancePercentage`, `ShouldDither`, `DeterminedHistogramADU`, `Validate`, `Execute`)
- `IImageSaveMediator` (`Enqueue`, `BeforeImageSaved`, `BeforeFinalizeImageSaved`, `ImageSaved`, `Shutdown`; `IMediator<IImageSaveController>.RegisterHandler`), `ImageSavedEventArgs.MetaData` / `PathToImage`
- `IImageData.Data.FlatArray`, `IImageData.Properties` (`Width`, `Height`, `BitDepth`), `ImageMetaData` (`FilterWheel.Filter`, `Camera.Gain/Offset`, `Image.ExposureTime`, `GenericHeaders`)
- `ICameraMediator.SetReadoutModeForNormalImages`, `CameraInfo.ReadoutModeForNormalImages`
- `ITwilightCalculator` (MEF import required by `SkyFlat`)
- `IImagingMediator.CaptureImage` (diagnostic test image only), `AstroUtil.GetSunAltitude`, `IWeatherDataMediator` → `WeatherDataInfo.SkyQuality` (optional SQM)
- `ITelescopeMediator.SlewToTopocentricCoordinates` / `SetTrackingEnabled` / `SlewToCoordinatesAsync`
- Sequence JSON: NINA deserializes with default Newtonsoft settings (unknown properties ignored, enums as integers), so removed properties (`SimulationMode`, `WhenNoFlatsRequired`) do not break existing sequences. The removed `RunSkyFlatCampaignInstruction` type is replaced by NINA's `UnknownSequenceItem` placeholder when an old sequence is loaded.

## Security

Sun separation limit on pointing, no bypass of NINA safety, SQM optional and never required.
