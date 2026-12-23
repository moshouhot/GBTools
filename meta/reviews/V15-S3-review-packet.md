# Stage Review Packet — V15-S3: Standalone Standard Pack Studio (`tools/`), DWG Extraction (`GBTEXPORTPACK`), OOXML `.xlsx`, `.gbtpack` & Installer `--pack` Binding

- **Stage ID**: `V15-S3`
- **Review Policy**: **v1.5 P0-Only** (`meta/v15_gate_status.json` -> `review_policy.mode = "P0_ONLY"`, validated by `scripts/Test-V14VerdictJson.ps1` & `scripts/Test-V14GateStatus.ps1`). Only real `P0` defects trigger `review_failed` and enter `open_blockers`; `P1` and `P2` are advisory memo-only and MUST be reported honestly in Markdown and JSON (never faked as `0`).
- **Pre-Stage Action Plan**: `.agent/plans/V15-S3-codex-plan.md`
- **Verified Host API Contract**: `.agent/api-contract-V15-S3.md`
- **Base Ref**: `997152751795a0cfbf57849dce85576474db2034`
- **Round 1 Tree Ref**: `8010b6e163bc44b90ad03cc67eb509700379690b`
- **Implementer Provenance**:
  - Slices `V15-S3a`–`V15-S3g`: Hyper-V VM Claude (`claude-opus-5-5 / medium`), thread `mcp:bdc54d48-30aa-492e-85e8-db9f8fa7fb6e`.
  - Slices `V15-S3h`–`V15-S3k`: Hyper-V VM Claude (`claude-sonnet-5-6 / high`, per updated `meta/v15_gate_status.json`), thread `mcp:3048500c-2aa3-41a3-9805-ed78c8fa6d91`.
  - Independent Cross-Model Reviewer: Host Codex (`codex / gpt-6.3-astra / medium`, `gpt` family — strictly heterogeneous from both `gemini` controller and `claude` implementer).

## 1. Stage Scope & Deliverables (11 Slices `S3a`–`S3k`)
1. **Shared Pack Core & Safe `.gbtpack` Archive (`tools/Shared/`)**:
   - `tools/Shared/GbtPackCore.projitems` & `tools/Shared/GbtPackArchive.projitems`: zero-CAD-reference pure-BCL source closure shared by both `GBToolsPackStudio` and `GBToolsInstaller`.
   - `tools/Shared/GbtPackArchive.cs` & `tools/Shared/GbtPackSource.cs`: flat ZIP `.gbtpack` creation + strict fail-closed extraction (pre-scan all entries before write, rejects Zip Slip / backslashes / absolute / drive / device names / symlinks / case-duplicates / file-dir collisions / undeclared entries / zip bombs via actual streamed decompressed byte counter, validates `manifest.json` first via `GbtPackLoader.TryParseManifestBytes`, writes with `FileMode.CreateNew`, verifies via `GbtPackLoader.TryLoad`).
2. **Standalone Standard Pack Studio (`tools/src/`, `GBTools院标管理器.exe`, `net48` x64 WPF + English JSON CLI)**:
   - `PackProject.cs`, `PackJsonWriter.cs`, `PackCompiler.cs`, `StudioService.cs`, `Program.cs`, `CommandLine.cs`: editable project (`project.json` v1) separated from published release dir & `.gbtpack`; deterministic UTF-8 no-BOM JSON writer; full compile verification (`GbtPackLoader.TryLoad` + isolated temp `GbtPackCache` sync + `TryLoadCurrent` + `GbtPackResources` PNG/DWG check); dual-output atomic promotion & rollback; 7 English JSON CLI commands (`--new-project`, `--validate`, `--export-xlsx`, `--import-xlsx`, `--inspect-dwg`, `--import-dwg`, `--build-pack`) + `--help`/`--version`.
   - `Xlsx/XlsxWriter.cs`, `Xlsx/XlsxReader.cs`, `Xlsx/PackWorkbook.cs`: zero-GPL, zero-Office pure-managed OOXML `.xlsx` 3-sheet (`layers`, `styles`, `disciplines`) bidirectional exporter/importer reading/writing raw project JSON (preserving per-discipline optional arrays, omitted optional dimension fields, leading zeros, Chinese UTF-8, `inlineStr` + `sharedStrings` rich text, sparse A1 addressing, DTD/external-rel/formula/error-cell rejection, `DIMTIH=1`/`DIMTOH=1` red line enforced, non-destructive output to new project dir).
   - `Extraction/DwgSnapshotImporter.cs`: read-only inspection & non-destructive import of CAD `GBTEXPORTPACK` snapshots with ambiguity rejection (`text_style_ambiguous` / `dim_style_ambiguous`), exact inverse dim-ratio calculation, reserved/system/unsupported layer filtering, `GbtAttributeMapping.Recommend` V2 rule generation without fake `framePath`, and `DIMTIH=1`/`DIMTOH=1` preservation.
   - `MainWindow.xaml` / `MainWindow.xaml.cs`, `scripts/build-studio.ps1`, `tools/tests/check-studio.ps1`, `tools/README.md`: 4-tab Chinese WPF studio calling `StudioService` with `_busy` guard, single-EXE build script, and pure-ASCII standalone black-box delivery check.
3. **CAD-Side Read-Only DWG Extraction (`src/GbtTemplates/`)**:
   - `GbtDwgPackSnapshot.cs` (pure BCL), `Draw/GbtDwgPackReader.cs` (strict `OpenMode.ForRead` only, dual-host `#if AUTOCAD ... #else ...`, captures uninserted block `AttributeDefinition`s + constant & duplicate tags), `GbtCommands.ExportPack.cs` (`GBTEXPORTPACK`, headless-safe CLI), `GbtCommands.cs` (`GBTHELP` updated), `GbtSelfTest.ExportPack.cs` + `GbtSelfTest.cs` (Section 11 `EXPORT-01`..`EXPORT-08`).
4. **Installer `--pack <path>` Transactional Binding (`installer/src/` + `GbtPackCache.cs` internal seams)**:
   - `src/GbtTemplates/GbtPackCache.cs`: minimal `internal` mutex-protected raw `selection.json` & `<packId>\current.json` snapshot/restore seams with drift detection.
   - `installer/src/InstallerState.cs`: explicit `PackCacheRoot` & `PackSourceRoot` (strictly isolated inside `<demoDir>\GBTools\` in demo mode, never touching live `%LocalAppData%\GBTools` or `GbtPackRuntime.Default`).
   - `installer/src/PackBindingModels.cs`, `PackBindingService.cs`, `Models.cs`, `InstallerService.cs`: static read-only preview, local dir / UNC / `.gbtpack` binding (materializing archives to stable `<PackSourceRoot>\<packId>\<version>-<id>`), min-target `minPluginVersion` validation across mixed net48/net8 instances, `SyncAsync` + independent `GbtPackRuntime.EnsureInitialized()` readback, single commit point `SaveState` with full rollback of `selection.json` AND `current.json` (protecting same-packId upgrades), multi-instance shared receipt with last-instance uninstall restore, external drift protection, and `recover` support.
   - `installer/src/CommandLine.cs`, `MainWindow.xaml/.cs`, `installer/tests/check-delivery.ps1` (`I18`), `installer/README.md`.

## 2. Out of Scope & Disclosed Unverified Boundaries
- Deferred to `V15-S4`: AutoCAD native Ribbon tab, WPF dockable `PaletteSet`, `GBTRESTYLE` pack rules upgrade, unified `artifacts/v1.5.0/` layout, 4-host (2018/2024/2025/2026) final release check, and top-level `README.md`/`CHANGELOG.md`.
- High-risk gates respected: `meta/gate_status.json` & `meta/v14_gate_status.json` untouched; original v1.2 archives untouched; `DIMTIH=1`/`DIMTOH=1` default preserved; no batch printing; no live HKCU AutoCAD registry writes; no `git push`.
- Disclosed environment boundaries (not host-verified interactively):
  - BricsCAD 27 binary (no SDK on host; `#if AUTOCAD ... #else ...` preserved).
  - Real Microsoft Excel GUI open/re-save roundtrip (pure OOXML structure + `sharedStrings` + rich text + reordered sheet fixtures verified programmatically).
  - Live SMB/UNC network share readback (offline/timeout failure paths verified via injected `sourceFileReaderOverride`).
  - Manual mouse click-through of WPF desktop dialogs (STA WPF `MainWindowTests` for both Studio and Installer verified programmatically).

## 3. Deterministic Verification Evidence (`.agent/evidence/V15-S3-r1.log`)
- Dual-TFM plugin build (`net48` + `net8.0-windows`): **0 warnings, 0 errors**, 0 leaked host DLLs; `GbtTemplates.Tests`: **2,698 × 2 PASS**.
- `GBToolsPackStudio` (`net48 / x64`): **0 warnings, 0 errors**; `GBToolsPackStudio.Tests`: **240 / 240 PASS**; `build-studio.ps1` + `check-studio.ps1`: **`STUDIO DELIVERY CHECK PASS`**.
- `GBToolsInstaller` (`net48 / x64`): **0 warnings, 0 errors**; `GBToolsInstaller.Tests`: **128 / 128 PASS**; `build-installer.ps1` + `check-delivery.ps1`: **`DELIVERY CHECK PASS (17/17)`** (including `I18`).
- Live AutoCAD 2024 (`net48`) & AutoCAD 2026 (`net8.0-windows`) `accoreconsole.exe`: Sections 0–11 (`EXPORT-01..08`) **`RESULT=PASS failures=0`** + live `GBTEXPORTPACK` (69,186 bytes identical) chained end-to-end through `GBTools院标管理器.exe` (`--inspect-dwg` -> `--new-project` -> `--import-dwg` -> `--export-xlsx` -> `--import-xlsx` -> `--build-pack` -> `--validate`) -> `GBTools安装器.exe --demo-dir` (`install --apply --pack` -> `list` -> `uninstall --apply`) — ALL PASS.
- `git diff --check`: PASS; PS1 7-bit ASCII audit: PASS; `Test-V14GateStatus.ps1`: PASS.

## 4. Review History
| Round | Date | Reviewer | Ref ID | Tree Ref | Verdict | P0 | P1 (Advisory) | P2 (Advisory) | Open Blockers |
|---:|---|---|---|---|---|---:|---:|---:|---|
| 1 | 2026-12-23 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3A951652b6-e247-4d36-9417-947cbbe09b14%3Adelegate-task%3A326156d3-1f06-4e1c-a529-043db5f4a572` | `8010b6e163bc44b90ad03cc67eb509700379690b` | `review_failed` | 2 | 1 | 0 | `["V15-S3-R1-01", "V15-S3-R1-02"]` |
| 2 | 2026-12-23 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3A951652b6-e247-4d36-9417-947cbbe09b14%3Adelegate-task%3A67521a27-15e0-4bcf-b40c-5674e268ca56` | `16bc42ff25f31d29931ac257006d219172176bf5` | `APPROVED` | 0 | 2 | 0 | `[]` |

## 5. Round 1 Findings & Advisory Memos
| ID | Severity | Location | Finding | Status |
|---|---|---|---|---|
| `V15-S3-R1-01` | **P0** | `installer/src/PackBindingService.cs:476-483` | `PrepareRestoreChange` / `PlanRestore` conflated `TrySnapshotRawPointer` read failure (locked/unreadable/corrupt) on `EarlierPointers` with confirmed external drift and silently dropped restore responsibility before clearing the receipt. | **Closed in R2** (`PackBindingService.cs:436-564`) |
| `V15-S3-R1-02` | **P0** | `installer/src/PackBindingService.cs:541-558` | `CompleteRestore` (and materialized dir cleanup) called `Directory.Delete(path, true)` checking only `_sourceRoot` prefix without verifying exact installer-owned file inventory & SHA-256 hashes, risking recursive deletion of user-added or user-modified files. | **Closed in R2** (`PackBindingModels.cs:22-42,66,75,113,130`, `PackBindingService.cs:223-243,306-316,570-666`, `InstallerService.cs:320-325,341-345,364-372,486-487`) |
| `V15-S3-R1-03` | P1 (Advisory) | `installer/src/InstallerService.cs:162,202-205,366,382-384` | Shared pack binding `minPluginVersion` precheck computes min version across currently selected targets rather than union with previously managed receipted instances (logged honestly under P0-Only policy; non-blocking). | Advisory Memo |
| `V15-S3-R2-01` | P1 (Advisory) | `installer/src/PackBindingService.cs:621-662` | Materialized dir cleanup verifies all present files against recorded inventory & SHA-256 hashes (protecting user-added/modified files), without reverse-checking whether a user previously deleted one of the installer's own files (logged honestly under P0-Only policy; non-blocking). | Advisory Memo |

## 6. Structural Invariant & Fix Map (Round 2)
**Structural Invariant (<= 5 lines)**:
1. Every managed pointer (`Current` + all `EarlierPointers`) has 3 strictly distinct states during restore planning/execution: `(a) Readable & Expected -> Restore`, `(b) Readable & Confirmed Drifted -> Preserve external value (skip)`, `(c) Unreadable / Corrupt / Locked -> Fail closed (refuse uninstall, preserve receipt)`.
2. No installer-materialized directory (`MaterializedSourceDir` or `EarlierMaterializedDirs`) may EVER be deleted unless a full walk verifies zero reparse points, zero extra files/subdirs outside the recorded manifest inventory, and 100% SHA-256 byte equality for every recorded file (including `manifest.json`); any mismatch or read error preserves the entire directory untouched with a clear diagnostic.
3. All regression negative controls and positive controls exercise the exact public `InstallerService` / `PackBindingService` entrypoints (zero private helper shortcuts).

| Blocker ID | Implemented Fix | Regression Verification (`.agent/evidence/V15-S3-r2.log`) |
|---|---|---|
| `V15-S3-R1-01` | `PackBindingService.cs:461-564`: explicit 3-way pointer state check on active and all `EarlierPointers` in `PlanRestore`, `PrepareRestoreChange`, and `ApplyRestore`; locked/unreadable/corrupt pointer refuses uninstall and preserves receipt & backups. | `PackBindingTests.cs:654-955`: public `InstallerService` `A-v1 -> A-v2 -> B` with locked `A\current.json` refuses `PlanUninstall`/`ApplyUninstall` preserving receipt, then succeeds after unlock restoring original selection + exact `A-v1` bytes. |
| `V15-S3-R1-02` | `PackBindingModels.cs:22-42` + `PackBindingService.cs:223-243,306-316,570-666` + `InstallerService.cs:323,344,364-372,487`: persists exact materialized file inventory (relative path + SHA-256) for current & earlier materialized dirs; verifies entire tree (no extra files/dirs/links, exact SHA-256) before deleting, else preserves dir byte-for-byte with diagnostic. | `PackBindingTests.cs:654-955`: public `InstallerService` tests cover unmodified current/earlier dir cleanup, user-added file, user-modified file, extra folder, missing inventory, and rollback preservation (+18 new tests; `GBToolsInstaller.Tests` 146/146 PASS, `check-delivery.ps1` 17/17 PASS). |
