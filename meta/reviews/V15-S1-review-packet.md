# Stage Review Packet — V15-S1: Standard Pack Runtime Kernel, Local Cache & UNC Sync, and `builtin-gb` Migration

- **Stage ID**: `V15-S1`
- **Review Policy**: **v1.5 P0-Only** (`meta/v15_gate_status.json` -> `review_policy.mode = "P0_ONLY"`, validated by `scripts/Test-V14VerdictJson.ps1` & `scripts/Test-V14GateStatus.ps1`). Only real `P0` defects trigger `review_failed` and enter `open_blockers`; `P1` and `P2` are advisory memo-only and MUST be reported honestly in Markdown and JSON (never faked as `0`).
- **Pre-Stage Action Plan**: `.agent/plans/V15-S1-codex-plan.md`
- **Base Ref**: `32ca074ed0a6ae9b128faf3719229f9005cb4101`
- **Round 1 Tree Ref**: `ac917b8fd010d4ef5a3f29e0cfd772e47a50f061`
- **Round 2 Tree Ref**: `c35b9fd118c3cff565312ea8023d853d8c3892a1`
- **Implementer Thread (Hyper-V VM Claude `claude-opus-5-5/medium`)**: `mcp:b7bb967f-608c-4290-82f6-91c99fd5a94d` (brand-new thread for `V15-S1`, reused across slices `V15-S1a` -> `V15-S1b` -> `V15-S1c`)

## 1. Stage Scope & Deliverables
1. **Slice V15-S1a — Compiled Standard Pack Model, Strict Dual-TFM JSON & Fail-Closed Loader**:
   - `src/GbtTemplates/GbtStandardPack.cs`: immutable compiled pack domain model (`GbtPackFile`, `GbtPackManifest`, `GbtPackTextStyleSpec`, `GbtPackDimStyleSpec` with `AlignDimTextWithDimensionLine => false`, `GbtPackTitleBlockRef`, `GbtPackCheckRuleRef`, `GbtStandardPack` with defensive cloning on every accessor and `CreateBuiltin()` baseline snapshot).
   - `src/GbtTemplates/GbtPackLoader.cs`: fail-closed `TryReadManifest`, `TryLoad`, `TryResolveFile`, `ComputeSha256` (pure BCL compatible with `net48` + `net8.0-windows`, raw-byte SHA-256 verification before parsing, size/count caps, strict `schemaVersion=1`, pack ID & Windows device name checks, numeric 3-part `minPluginVersion <= pluginVersion`, path-traversal & reparse-point containment guards, strict semantic validation of `disciplines.json`, `layers.json`, `styles.json`, `titleblocks.json`, `checks.json`, rejecting invalid raw font/layer/linetype/lineweight values and external attempts to flip `DIMTIH/DIMTOH`).
   - `src/GbtTemplates/GbtJson.cs`: shared strict pack JSON parser (`TryParsePackObject` / `TryParsePackBytes`) rejecting duplicate keys (case-insensitive) and type coercions identically on `net48` and `net8.0-windows` while leaving legacy `settings.json`/`profiles.json` last-wins behavior unchanged.
   - `src/GbtTemplates/GbtTemplates.csproj`: bumped `Version` to `1.5.0`, `AssemblyVersion`/`FileVersion` to `1.5.0.0`; zero new runtime DLLs; `#if AUTOCAD` / BricsCAD conditional compilation intact.
2. **Slice V15-S1b — Local Versioned Cache, Incremental Sync & Timeout/Late-Task Fencing**:
   - `src/GbtTemplates/GbtPackCache.cs`: versioned snapshot cache under `%LocalAppData%\GBTools\packs\` (injectable root for tests) with `selection.json`, `<id>\current.json`, immutable `<id>\snapshots\<safeId>\`, and per-run `<id>\staging\<runId>\`. Reuses `GbtPackLoader.TryLoad` exclusively (no second lenient loader). Incremental staging reuses verified cached files with matching SHA-256, rejects same-version modified content and silent downgrades, checks source manifest stability before commit, publishes via same-volume `Directory.Move` + per-pack named `Mutex` + atomic `File.Move`/`File.Replace`, preserves previous verified snapshot for degraded fallback, never overwrites corrupted `selection.json`/`current.json`, and enforces `GbtPackCommitGate` mutual exclusion between timeout and commit so late blocked workers cannot publish.
   - `src/GbtTemplates/GbtPackRuntime.cs`: process-wide runtime owner with generation counter, `EnsureInitialized()` (local-disk only, never blocks on UNC), single-flight `StartBackgroundSyncIfConfigured` + command-boundary `TryApplyPendingResult`, `TryActivateBuiltin`, `TryActivateCached`, `BindAndSyncSource`, `SyncConfiguredAndApply`, and `AsyncLocal` `UsePackScope` for safe test/selftest isolation.
3. **Slice V15-S1c — Active Pack Integration, CAD Commands & Live `GBTSELFTEST`**:
   - `src/GbtTemplates/GbtCatalog.cs`, `GbtLayerCatalog.cs`, `GbtSettings.cs`, `GbtTitleBlockModel.cs`, `GbtFrameRecommendation.cs`, `Draw/GbtDrawing.cs`, `UI/GbtForm.cs`: active pack delegation preserving all public static built-in baseline fields and exact `8 common + 2 add-on for 6 disciplines` parity; `Normalize()` never injects pack defaults; `CreateDefault()` & `CreateWorkingSettings()` handle foreign disciplines safely without mutating persisted `settings.json`/`profiles.json`; `SanitizeLegacyFields` continues using built-in historical catalog; `GBTBUILD` builds only the active pack's disciplines with active text style defaults and horizontal dim text (`1/1`).
   - `src/GbtTemplates/GbtPackCommands.cs`, `GbtCommands.cs`: pure-logic pack command workflow & formatting (`GBTPACK` `S/L/B/C/P`, `GBTPACKSYNC` with bounded 15s timeout, `GBTHELP` update, command-boundary `PreparePackRuntime` on business commands without touching `GBTSELFTEST`).
   - `src/GbtTemplates/GbtSelfTest.cs`: wraps historical sections 1–8 in `builtin-gb` scope and adds Section `9 standard pack runtime` (`PACK-01`..`PACK-08`) with isolated temp directories and real CAD side-database commit + post-commit read-back verification (`PACK-07`).

## 2. Out of Scope & High-Risk Boundaries
- Deferred to `V15-S2`: 3-layer attribute mapping execution, enterprise custom DWG frame/symbol insertion, thumbnail rendering, `GBTMAP` wizard.
- Deferred to `V15-S3` / `V15-S4` / `v2.0`: standalone pack studio (`tools/`), Excel import/export, installer `--pack` binding, Ribbon, WPF `PaletteSet`, `GBTCHECK` compliance executor.
- High-risk gates strictly respected: default `DIMTIH=1`/`DIMTOH=1` preserved; frozen `meta/gate_status.json` & `meta/v14_gate_status.json` untouched; original v1.2 archives untouched; no batch printing; no live HKCU AutoCAD registry writes; no `git push`.
- Untested environment boundaries disclosed: BricsCAD 27 binary (no SDK on host), real SMB/UNC share (verified via local directory + deterministic blocking/fault test seams), interactive AutoCAD GUI modal click-through (headless `accoreconsole.exe` + unit tests).

## 3. Deterministic Verification Evidence
- Evidence log: `.agent/evidence/V15-S1-r1.log`, `.agent/evidence/V15-S1-r2.log`
- `dotnet build src/GbtTemplates/GbtTemplates.csproj -c Release`: **0 warnings, 0 errors** (`net48` + `net8.0-windows`), 0 leaked Autodesk/third-party runtime DLLs.
- `dotnet test tests/GbtTemplates.Tests/GbtTemplates.Tests.csproj -c Release`: **2,577 / 2,577 PASS** (`net8.0-windows`) & **2,577 / 2,577 PASS** (`net48`), 0 failures, 0 skipped (+19 R2 regression tests).
- Live AutoCAD 2024 (`net48`) `accoreconsole.exe`: `.agent/evidence/V15-S1-r2-selftest-2024.txt` — `RESULT=PASS failures=0` (257 lines, Sections 1–9).
- Live AutoCAD 2026 (`net8.0-windows`) `accoreconsole.exe`: `.agent/evidence/V15-S1-r2-selftest-2026.txt` — `RESULT=PASS failures=0` (259 lines, Sections 1–9).
- `git diff --check`: PASS (exit 0).

## 4. Review History
| Round | Date | Reviewer | Ref ID | Tree Ref | Verdict | P0 | P1 (Advisory) | P2 (Advisory) | Open Blockers |
|---:|---|---|---|---|---|---:|---:|---:|---|
| 1 | 2026-12-22 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3Ac629e8af-1a93-41b5-88cf-9e0569a7d387%3Adelegate-task%3A75b90a65-23df-4048-ac05-a40a4ad4123a` | `ac917b8fd010d4ef5a3f29e0cfd772e47a50f061` | `review_failed` | 4 | 1 | 0 | `V15-S1-R1-01`, `V15-S1-R1-02`, `V15-S1-R1-03`, `V15-S1-R1-04` |
| 2 | 2026-12-22 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3Ac629e8af-1a93-41b5-88cf-9e0569a7d387%3Adelegate-task%3A3555b78c-bc74-4174-b1ee-864224c6945a` | `c35b9fd118c3cff565312ea8023d853d8c3892a1` | `APPROVED` | 0 | 1 | 0 | `[]` |

## 5. Findings & Fix Map

### Structural Invariant (Round 2 Fix Guardrail)
1. **Persistence vs Active-Catalog Separation**: Persisted profiles in `profiles.json` preserve any non-empty discipline identity & fields regardless of whether `builtin-gb` or an external pack is currently active; only working copies/new defaults adapt to the active pack.
2. **Corrupt Selection Fail-Closed Write Guard**: `TrySaveSelection` never overwrites an existing unparseable `selection.json`; runtime state mutates only when disk persistence succeeds.
3. **Snapshot-Identity Convergence**: `GbtPackRuntime` tracks its in-memory snapshot ID (`_currentSnapshotId`) so an `Unchanged` disk sync still adopts a newer snapshot published by another process at the command boundary.
4. **CAD Symbol-Table Pre-Activation Gate**: Every external discipline name must satisfy AutoCAD symbol-table legality and final `DimStyleName` length/uniqueness before `TryLoad` succeeds.

| ID | Severity | Status | Root Cause & Fix Summary | Regression Verification (Shared Public Path) |
|---|---|---|---|---|
| `V15-S1-R1-01` | P0 | Closed in R2 | Added `internal GbtSettings.NormalizeForPersistence()` used by `GbtJson` strict profile/slot parsing and `GbtStateStore` profile writes so non-builtin disciplines and fields survive `external -> builtin-gb mutate -> external` round-trip while keeping `Normalize()` untouched. | `StateStore_ForeignDisciplineProfile_SurvivesBuiltinMutations_R1_01` & `NormalizeForPersistence_Builtin_BlankAndKnownNames_BehaveLikeNormalize` (`2577x2` PASS). |
| `V15-S1-R1-02` | P0 | Closed in R2 | `GbtPackCache.TrySaveSelection` validates any existing `selection.json` under the selection mutex and refuses to overwrite corrupt files; `GbtPackRuntime` B/C/P flows keep runtime state, error visibility, and disk bytes intact on refusal. | `CorruptSelection_CacheSave/Builtin/Cached/Path_..._R1_02` + `ValidSelection_PathBuiltinCached_AllSucceed_R1_02_PositiveControl` (`2577x2` PASS). |
| `V15-S1-R1-03` | P0 | Closed in R2 | `GbtPackRuntime` tracks `_currentSnapshotId`; `CompleteLocked` promotes a verified shared-cache snapshot (`Unchanged` on disk with `CopiedFiles == 0`) whenever in-memory snapshot/version lags behind, on both foreground sync and background command-boundary apply (preserving generation fencing). | `ForegroundSync/BackgroundSync_CacheUnchangedByOtherProcess_..._R1_03` + `FencedBySwitch` (`2577x2` PASS). |
| `V15-S1-R1-04` | P0 | Closed in R2 | Added `GbtPackLoader.IsValidDisciplineName` enforcing CAD symbol-table legality (banning `< > / \ " : ; ? * | , =`, backtick, control chars, >128 chars, and `DimStyleName` >255 chars) across `manifest.disciplines`, `defaultDiscipline`, and `disciplines.json` `items[].name`. | `DisciplineName_Illegal..._R1_04`, `Path_IllegalDisciplineName_..._R1_04` + AutoCAD 2024/2026 live `GBTSELFTEST` PASS. |
| `V15-S1-R1-05` | P1 (Advisory) | Logged only (P0-Only) | Advisory memo: `GbtCatalog` `ConditionalWeakTable` cache exposes mutable `DisciplineSpec` instances. Not blocking under v1.5 P0-Only policy. | N/A |
