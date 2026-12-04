# Changelog

## 0.0.15 — 2026-12-04 (test release)

### Added
- File-pattern tokens `$$SFCMCAMPAIGN$$`, `$$SFCMKEY$$`, `$$SFCMMODE$$` for NINA's image file pattern (e.g. one folder per campaign: `SkyFlats\$$SFCMCAMPAIGN$$\$$FILTER$$\…`). Non-SFCM images get `NoCampaign`. Validated flats now also carry the `SFCMKEY` FITS keyword.

## 0.0.14 — 2026-12-04 (test release)

### Changed
- Pre-check also uses the slope between its two probes: a level that does not rise with a longer exposure, or a bias-free prediction above 1.5 × the maximum, now skips NINA's exposure search (e.g. NINA's camera simulator in Random mode, whose level ignores the exposure time).

- Status bar: SFCM publishes one short structured entry (`L · sky flats  12 / 30  L 3 / 10  50.1% · 1.2s`) instead of a long sentence twice (SFCM and sequencer entries). The full sentence stays in the sequencer container and the log.

### Removed
- The legacy **Run Sky Flat Campaign** instruction. Use the **Sky Flat Campaign Container** (same engine, plus event containers and per-filter progress). Old sequences still load; NINA shows the removed instruction as an unknown item to replace.

## 0.0.13 — 2026-12-04 (test release)

### Added
- **Pre-check sky** (container → Advanced, on by default): before each NINA Sky Flats batch SFCM takes 1–2 unsaved probe exposures (first at the filter minimum). When they prove the sky is too bright or too dark for the filter, NINA's exposure search (up to ~20 frames, possibly near the maximum exposure) is skipped. Retries while waiting for twilight then cost one short exposure. Probes are never saved nor counted.

### Fixed
- Options page help texts wrap instead of being cut on the right.

## 0.0.12 — 2026-12-04 (test release)

### Changed
- **Acquisition now runs NINA 3.2's native Twilight Sky Flats** (`SkyFlat`) for each filter batch: exposure search, twilight exposure compensation, capture, filter change and dithering are NINA's. SFCM's own exposure estimator, probe loop and deferred-save camera adapter are removed.
- **Validation before save is kept**: SFCM passes its own save mediator to `SkyFlat`; every frame NINA wants to save is checked first (central-ROI median within target ± tolerance, saturated fraction, filter/gain/offset). Rejected frames are never written.
- **A flat is counted only when NINA confirms the file was written** (`ImageSaved`), never when it is merely queued. Each saved file is recorded in a new `savedFlats` ledger (path, exposure, median, saturation, sun altitude, optional SQM); the same path is never counted twice.
- **Filter order is chosen explicitly** on the container and the legacy instruction, with a description. **Manual** (new default) and **User priority** are strict: SFCM waits for the next filter in order instead of jumping ahead. Adaptive and the other strategies are kept and documented; existing sequences keep their saved strategy.
- The window is also checked while NINA runs; when it closes, the native instruction is cancelled and the session stops cleanly.
- Per-filter progress (validated / target / minimum / remaining / rejected) in the container and on the options page.
- **Twilight window bounds are configurable** on the options page (evening/morning Sun-altitude Min/Max, default −12° / −1°; limited to −20…+10°, reversed values swapped). They were fixed in code before.
- Per-filter readout mode (`-1` = unchanged) is applied before the batch and restored afterwards.
- **Dither flats** is now honoured (passed to NINA Sky Flats).
- **Use SQM** now records the SkyQuality reading with each saved flat; it never affects acquisition (previously the reading was taken and discarded).
- Retry waits ("Retry wait min/max", formerly probe waits) default to 30–120 s with a 10 s floor, because each retry is a full NINA exposure search.
- Median statistics use an O(n) histogram; full scale always comes from the image bit depth (no 65535 fallback in live acceptance).

### Removed
- Dry-run and simulation modes, SFCM's simulated camera/filter wheel, the camera/SQM "brightness providers" and the `WhenNoFlatsRequired` option of the legacy instruction. Use NINA's equipment simulators to rehearse a sequence.
- The "≈ADU @16-bit" preview column.

### Migration
- Campaign files are upgraded from schema 1 to schema 2 on load (adds `campaignKey` and an empty `savedFlats` ledger). Accepted/rejected counts are unchanged. Once saved as schema 2, older SFCM versions refuse the file (restore `.bak` to downgrade).
- Filter configuration keeps schema 2; the legacy `targetAdu`/`aduTolerance` fields are still migrated from schema 1 but no longer written.
- Old sequences load unchanged (removed properties are ignored by NINA's deserializer).

## 0.0.11 — 2026-09-30

### Fixed
- Clear the SFCM application-status message when a sky-flat session finishes, skips, faults, or is cancelled. NINA keeps source statuses indefinitely until they are explicitly cleared, which could leave the final `StoppedByWindow` message visible during later imaging.
- Clear both NINA status channels used by SFCM: the sequencer progress channel and the application-status mediator.
- Guard asynchronously marshalled progress callbacks so a late callback cannot re-publish stale SFCM text after teardown.
- Apply the same cleanup to the legacy **Run Sky Flat Campaign** instruction.

## 0.0.10 — 2026-09-27

### Changed
- Refreshed the NINA plugin information card with the correct author, homepage, repository, changelog, tags, copyright, short description, and a fuller feature-oriented long description.
- Added plugin visuals for NINA: Options/per-filter configuration as the featured image, Advanced Sequencer lifecycle events as the primary screenshot, and advanced twilight/campaign settings as the alternate screenshot.
- All NINA image metadata now uses stable raw GitHub URLs from the canonical `grm/sky-flat-campaign-manager` repository.
- Added and packaged the MPL-2.0 license alongside the plugin.

## 0.0.9 — 2026-09-26

### Added
- Configurable **Skip late evening start** guard (default ON) with **Latest evening start** Sun altitude defaulting to **-10°**. If an Evening sky-flat session begins after that soft cutoff, SFCM skips the run before any mount movement and returns control to the NINA sequence.
- The soft cutoff is evaluated only when the session starts; a flat campaign already in progress may continue until the hard astronomical window closes.
- Morning sessions intentionally have no soft start cutoff and continue using any remaining valid morning twilight until the hard window limit.

### Changed
- Hard `TooLate` twilight checks now run during preflight before `Campaign Required` and before mount positioning, so late roof openings do not cause unnecessary slews or misleading start notifications.

## 0.0.8 — 2026-09-26

### Fixed
- **Crash when loading/rendering a playlist containing Sky Flat Campaign Container on NINA 3.2.** Read-only status properties (`FlatsRequired`, `FlatsAccepted`, `FlatsRemaining`, `CurrentFilter`, and `ProgressText`) now use explicit `Mode=OneWay` WPF bindings.
- The legacy `Run Sky Flat Campaign` progress display is also explicitly OneWay.
- Added a regression test to prevent implicit write-back bindings from being reintroduced.

## 0.0.7 — 2026-09-26

### Fixed
- **Sky Flat Campaign Container editor crash / drag-and-drop.** Custom lifecycle event areas now follow Target Scheduler's proven NINA pattern: the drop surface binds directly to the nested event container, uses `DetachingExpander`, and keeps `DropIntoBehavior` on the actual event-container DataContext.
- Nested event containers are no longer re-parented during every outer-container `AfterParentChanged()`; their parent is reset immediately before execution instead, avoiding editor-time structural side effects when adding, moving, or loading the container.
- Container cloning now mirrors NINA/Target Scheduler semantics more closely: inherited items/conditions/triggers and nested hook instructions are cloned and reattached to the correct owner.
- Instructions inside lifecycle event containers are explicitly initialized, improving compatibility with ordinary NINA instructions and Ground Station notifications.

## 0.0.6 — 2026-09-26

### Added
- **Sky Flat Campaign Container** for NINA Advanced Sequencer, patterned after Target Scheduler's blocking custom event containers. It evaluates the campaign itself and can cleanly skip when no flats are required.
- Blocking lifecycle hooks: **Campaign Required**, **Campaign Not Required / Skip**, **Before/After Wait**, **Before/After Filter**, **Campaign Completed**, **Session Incomplete**, and **Error**.
- Continuous twilight waits are treated as one wait episode, so adaptive 5–30 s feasibility probes do not spam Before/After Wait hooks.
- Per-event message templates with live placeholders such as `{remaining}`, `{required}`, `{filter}`, `{filterRemaining}`, `{exposure}`, `{adu}`, `{histogram}`, `{sunAltitude}`, `{stopReason}`, and `{duration}`.
- Ground Station/NINA 3.2 bridge: the resolved event message is exposed as the event container name, allowing a Ground Station child instruction to send `$INSTRUCTION_SET$` without a compile-time dependency on Ground Station.
- Unit coverage for skip/required/completion event ordering, wait-episode coalescing, blocking hook execution, event-message formatting, and incomplete-session behavior.
- **Sky Flat Flats Remaining** sequencer condition, exposing whether the campaign still needs flats so an outer sequence can skip the block when appropriate.

### Changed
- Morning/evening twilight handling is now adaptive: when the next ordered filter is not yet exposure-feasible, SFCM waits and retries rather than prematurely ending the campaign.
- Adaptive retry cadence defaults to 5–30 seconds and is configurable under **Advanced**.
- Rejected exposure-search probes are no longer saved to disk or NINA image history; only accepted flats are committed to the NINA save pipeline.
- Filter selection uses the exposure-feasibility frontier to avoid pointless probes on filters that cannot yet work while preserving the morning/evening ordering logic.

## 0.0.5 — 2026-08-03

### Fixed
- **Astronomical window is now direction-aware.** `IAstronomicalWindowService.Evaluate` classifies the sun altitude as `TooEarly` / `Open` / `TooLate` relative to the resolved Morning/Evening mode. Previously the session runner treated "not open yet" and "already closed" identically and would wait up to `MaxWaitMinutes` even when the twilight window had already passed and could not reopen. `TooLate` now stops immediately (`EveningSkyTooDark` / `MorningSkyTooBright`), never waits, and is reported as a normal closed-twilight outcome rather than a fault.
- **Exposure feasibility now uses the unclamped required exposure.** `IFlatExposureEstimator.Estimate(...)` returns `UnclampedExposureSeconds` (the exposure the sky actually requires) alongside `ClampedExposureSeconds` and an `ExposureFeasibility` (`TooShort`/`Feasible`/`TooLong`). Previously both the initial guess and every estimate were clamped into `[MinExposureSeconds, MaxExposureSeconds]` before the feasibility check ran, so "required exposure is outside the configured range" could never be detected. Waiting for a filter to become feasible is now also direction-aware (`ExposureFeasibilityRules.CanImproveByWaiting`): e.g. an evening required-exposure that is already too long means the sky is already too dark for that filter and waiting will never help.
- **All incomplete filters are evaluated before giving up.** The runner used to select one filter via the configured strategy and could end the session solely because that filter was infeasible, even if another incomplete filter (e.g. a broadband filter late in a narrowband-unfeasible evening) was still feasible. A per-session temporarily-unavailable-filter set also prevents the adaptive strategy from endlessly re-selecting a filter that keeps getting rejected.
- **Wait timers are now scoped per reason.** A single shared `waitStarted` timestamp meant `MaxWaitMinutes` effectively measured time since session start rather than continuous waiting for one specific reason. Astronomical-window waits and filter-feasibility waits now use independent, resettable timers that reset when the window opens, a feasible filter is found, or a frame is captured.
- **`LastSunAltitudeDegrees` now survives a restart.** It is persisted atomically inside `AcceptFlatAsync`'s single save (together with accepted count, exposure, and measured level) instead of being set on the in-memory object *after* the campaign was already saved. `ClosestToOptimalWindowStrategy` learning is no longer silently lost on a plugin/NINA restart.

### Changed
- **Normalized histogram brightness model.** Per-filter acceptance targets are now `TargetHistogramFraction` (0.0–1.0, shown as 0–100% in the UI — "Target histogram level") and `TargetToleranceFraction` (a percentage **of the target**, NINA-style — e.g. target 40% ± 10% of target ⇒ accepted range 36–44% of full scale). `maxAdu` is derived from the actual camera bit depth (`ICameraSettings.BitDepth`, verified — see `docs/INVESTIGATION.md`) instead of being assumed to be `65535`; 12-bit (4095), 14-bit (16383), and other depths are all supported. The acceptance algorithm still validates the robust **median** (not the mean); the log/UI label was corrected accordingly ("Measured median histogram level"), and the arithmetic mean is now reported as an additional, clearly-labelled diagnostic value only.
- Raw ADU values are still shown alongside the normalized percentage in diagnostics and logs (e.g. `Measured median: 39.2% / 25690 ADU`).
- `FilterCampaignSettings.MinimumAcceptableCount` now has defined semantics: enough accepted flats for a filter/campaign to be considered usable (`FilterCompletionStatus.MinimumReached`) without being fully done. Only reaching `TargetCount` marks a filter/campaign `Complete`; status is exposed as `Incomplete` / `MinimumReached` / `Complete` on `FilterProgress.Status` and `CampaignState.CompletionStatus`.
- Removed unused `AstronomicalWindowOptions` fields that had no runtime effect (`MaxDurationMinutes`, `MaxWaitMinutes`, `SafetyMarginMinutes`, `EarliestLocalTime`, `LatestLocalTime`, previously duplicated at the request level). `SkyFlatSessionRequest.MaxDurationMinutes`/`MaxWaitMinutes` are now the single source of truth for session time budgets; `AstronomicalWindowOptions` only defines *where* the window is (min/max sun altitude).
- Options UI: per-filter grid now shows **Target %** / **Tol % of target** (with a read-only `≈ADU @16-bit` preview column) instead of raw **ADU** / **±ADU** columns; global defaults are **Default target histogram level (%)** / **Default tolerance (% of target)**.

### Migration
- Existing `TargetAdu`/`AduTolerance` filter configuration is migrated automatically on first load (schema 1→2): `TargetHistogramFraction = TargetAdu / 65535`, `TargetToleranceFraction = AduTolerance / TargetAdu`. The stock defaults (`TargetAdu=25000`, `AduTolerance=2500`) migrate to `TargetHistogramFraction≈0.3815` (38.15%) and `TargetToleranceFraction=0.10` (10%), preserving prior acceptance behaviour on a 16-bit sensor. Migration only touches the filter *configuration* document — accepted/rejected campaign progress counts are never reset or invalidated by it.
- Global plugin settings `DefaultTargetAdu`/`DefaultAduTolerance` are superseded by `DefaultTargetHistogramPercent`/`DefaultTargetTolerancePercent` (defaults 38.15 / 10, matching the same legacy behaviour); the legacy settings are no longer read by new code.

### Added
- Unit tests: direction-aware window classification (`AstronomicalWindowTests`), direction-aware exposure feasibility (`ExposureFeasibilityDirectionTests`), histogram normalization / bit-depth / migration (`HistogramMigrationTests`), plus updated exposure/validator and session/SQM tests for the new fraction-based settings.

## 0.0.4 — 2026-08-01

### Added
- Per-filter campaign configuration in Options (enabled, count, ADU, gain, offset, binning, exposure bounds, evening/morning order)
- Settings persisted per NINA profile as `filter-config.<profileId>.json` under the SFCM state directory
- New filters seeded from Flat Wizard gain/offset/binning/exposure when available

## 0.0.3 — 2026-07-31

### Fixed
- Sequencer UI: CheckBox labels were invisible under NINA's toggle-switch style on Run / Diagnostic / Campaign Required

## 0.0.2 — 2026-07-31

### Fixed
- Options page: CheckBox labels were invisible under NINA's toggle-switch style; labels are now explicit TextBlocks
- Options page: show the effective campaign state directory when the field is left blank

## 0.0.1 — 2026-07-31

### Added
- Initial Sky Flat Campaign Manager plugin for NINA 3.2
- Advanced Sequencer instruction `Run Sky Flat Campaign`
- Conditions `Sky Flat Campaign Required` and `Sky Flat Window Available`
- Instructions `Reset or Invalidate Sky Flat Campaign` and `Sky Flat Diagnostic`
- JSON atomic campaign persistence with schema versioning
- Camera-only ADU exposure search; optional weather SkyQuality (SQM) hybrid mode
- Filter selection strategies (manual, recommended, adaptive, exposure-based, priority)
- Simulation / dry-run support and unit tests
- GitHub Actions CI + Release packaging
