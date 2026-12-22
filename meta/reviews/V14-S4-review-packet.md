# Stage Review Packet — V14-S4: Optional Dim Text Alignment, SHX/TTF Dual Fonts, Standard Layers & v1.4.0 Release

- **Stage ID**: `V14-S4`
- **Review Policy**: **v1.4 P0-Only** (`meta/v14_gate_status.json` -> `review_policy.mode = "P0_ONLY"`, validated by `scripts/Test-V14VerdictJson.ps1` & `scripts/Test-V14GateStatus.ps1`). Only real `P0` defects trigger `review_failed` and enter `open_blockers`; `P1` and `P2` are advisory memo-only and MUST be reported honestly in Markdown and JSON (never faked as `0`).
- **Pre-Stage Action Plan**: `.agent/plans/V14-S4-codex-plan.md`
- **Host API Pre-Probe Contract**: `.agent/api-contract-V14-S4.md`
- **Base Ref**: `a5d1d90b59575ab71dbdc8040cd06b3e7881b259` (`wip(V14-S3)`)
- **Round 1 Tree Ref**: `5d4d854afa1ddb62d997ba51e941fd5e86a9f61a`
- **Round 2 Tree Ref**: `7c8647696d15d7ff688e19936f7be1cc1803ecf4`
- **Implementer Thread (Hyper-V VM Claude `claude-opus-5-5/medium`)**: `mcp:858c54f6-d10a-40a7-8cee-832e5e0d9195` (brand-new thread for `V14-S4`, reused across slices `S4a` -> `S4b` -> `S4c`)

## 1. Stage Scope & Deliverables
1. **Slice S4a — Pure-Logic Settings Compatibility, Font Selection & Layer Catalog**:
   - `src/GbtTemplates/GbtSettings.cs`, `GbtValidation.cs`, `GbtTitleBlockModel.cs`, `GbtStateStore.cs`: added opt-in `AlignDimTextWithDimensionLine` (default `false` -> `DIMTIH=1, DIMTOH=1`), `FontMode` (`"TTF"`/`"SHX"`, default `"TTF"`), `TtfFontFile` (`"simfang.ttf"`), `ShxFontFile` (`"simplex.shx"`), `BigFontFile` (`"gbcbig.shx"`), `GbtAction.InitializeLayers` (leaves all 3 persisted state slots untouched). Preserved `CurrentSettingsVersion = 2` and `CurrentStateVersion = 3` so legacy v1.2/v1.3 JSON loads cleanly with default `1/1` and TTF while strict type checks reject malformed JSON.
   - `src/GbtTemplates/GbtFontSelection.cs`: pure-logic candidate deduplication, SHX pair requirement (primary + bigfont), BigFont fallback (`gbcbig.shx` -> `hztxt.shx`), SHX -> TTF fallback, and all-missing refusal.
   - `src/GbtTemplates/GbtLayerCatalog.cs`: 8 common `GBT-*` drafting layers (`GBT-构造线` non-plottable) + 6 representative discipline add-ons (2 layers each: 机械, 建筑, 结构, 电气, 给排水, 暖通空调); freshly cloned return lists; never duplicates reserved `GBT-图框/辅助/标题栏/符号`.
   - Dual-TFM tests: `FontSelectionTests.cs`, `GbtLayerCatalogTests.cs`, plus extended `DimStyleSemanticsTests.cs`, `NormalizeTests.cs`, `StateStoreTests.cs`.
2. **Slice S4b — CAD Font Coexistence, Alignment, `GBTLAYERS` & WinForms**:
   - `src/GbtTemplates/Draw/GbtCadStyles.cs`: host-verified Windows Fonts + `FindFile` probes, read-only text style coexistence (`GBT-仿宋`, `GBT-中文-TTF`, `GBT-中文-SHX` with `_1`..`_999` idempotent backoff — never overwrites existing `TextStyleTableRecord` or `db.Textstyle`), non-destructive `InitializeLayers` (only creates missing layers, never opens existing layers for write, catches specific missing-linetype `ErrorStatus` codes with `Continuous` fallback + diagnostic, never touches `db.Clayer`).
   - `src/GbtTemplates/Draw/GbtDrawing.cs`: `ApplyDimStyle` sets `Dimtih`/`Dimtoh` via `GbtValidation.ResolveDimTextHorizontal(s.AlignDimTextWithDimensionLine)`; `BuildAllDimStyles` maintains explicit `1/1` + TTF baseline; title block & `_v3` symbol compatibility checks include `TextStyleId` (backing off cleanly to `_1` on font mode switch without touching existing blocks/attributes).
   - `src/GbtTemplates/GbtActions.cs`, `GbtCommands.cs`, `UI/GbtForm.cs`: `GBTLAYERS` command & UI button sharing `InitializeLayers` (never calls `CommitState`), WinForms alignment checkbox & TTF/SHX font controls (mode switch never clears typed values), updated `GBTHELP` and upgraded `Gb16` test.
3. **Slice S4c — `GBTSELFTEST` Sections 6–8, Version `1.4.0`, Delivery Verification & Docs**:
   - `src/GbtTemplates/GbtSelfTest.cs`: extended clean-drawing preflight to check `GBT-*` text styles; appended Section `6` (D1–D6 dim text alignment), Section `7` (F1–F8 TTF/SHX coexistence, conflict backoff, simulated missing fallback & all-missing refusal, TTF->SHX->TTF round-trip + SaveAs/reopen), Section `8` (L1–L7 discipline layers, idempotence, customized locked/frozen/off/non-plottable preservation, `CLAYER` invariance, missing `.lin` fallback, and `doc.Database` uncommitted rollback).
   - `src/GbtTemplates/GbtTemplates.csproj`: bumped `Version` to `1.4.0`, `AssemblyVersion`/`FileVersion` to `1.4.0.0`.
   - `scripts/build-installer.ps1` & `installer/tests/check-delivery.ps1` (ASCII-only): added `-ExpectedPluginVersion` (auto-read from csproj) and real DLL AssemblyVersion/FileVersion + `info` JSON version verification (`V01`), keeping `installer/src/*` version-agnostic.
   - Updated `README.md`, `CHANGELOG.md`, `installer/README.md` with honest v1.4.0 documentation and live 4-host evidence.

## 2. Out of Scope & High-Risk Boundaries
- Default `DIMTIH=1` / `DIMTOH=1` strictly preserved (`AlignDimTextWithDimensionLine` defaults to `false`).
- Original `GBTools_国标标注模板_v1.2_*` archives, frozen `meta/gate_status.json`, and live user HKCU AutoCAD registry completely untouched; no `git push`.
- No batch printing, no cross-DWG restyle, no online font download, no industry standard certification claim.
- BricsCAD 27 binary untested on host (SDK not installed; `#if AUTOCAD` conditional compilation preserved and disclosed in `README.md`).

## 3. Deterministic Verification Evidence (G1–G4)
- Evidence log: `.agent/evidence/V14-S4-r1.log`
- G1: `scripts/build-all.ps1` — 0 warnings, 0 errors, 0 host DLL leaks; xUnit `2363/2363` PASS (`net48`) & `2363/2363` PASS (`net8.0-windows`); `git diff --check` PASS.
- G2: `dotnet test installer/tests/GBToolsInstaller.Tests.csproj -c Release -p:Platform=x64` — `88/88` PASS.
- G3: `scripts/build-installer.ps1` -> `artifacts\v1.4.0\` (3 clean files, both DLLs verified `1.4.0.0`); `installer/tests/check-delivery.ps1` -> `DELIVERY CHECK PASS (16/16)` including `V01`.
- G4 (4-host live `accoreconsole.exe` `GBTSELFTEST` loaded directly from `artifacts\v1.4.0\`):
  - AutoCAD 2018 (`net48`, `22.0s`): `.agent/evidence/V14-S4-selftest-2018.txt` (`run_id=97cd7b3a58c549f2a546c176fe07ed30`, 228 lines, `RESULT=PASS failures=0`, 0 notes)
  - AutoCAD 2024 (`net48`, `24.3`): `.agent/evidence/V14-S4-selftest-2024.txt` (`run_id=cc3e07b0be034dc6ac99212e3aa17c8b`, 226 lines, `RESULT=PASS failures=0`, 1 headless viewport note)
  - AutoCAD 2025 (`net8.0-windows`, `25.0`): `.agent/evidence/V14-S4-selftest-2025.txt` (`run_id=0e133748c55c4baca9c72a837d8c7a99`, 228 lines, `RESULT=PASS failures=0`, 0 notes)
  - AutoCAD 2026 (`net8.0-windows`, `25.1`): `.agent/evidence/V14-S4-selftest-2026.txt` (`run_id=f80cbe55a3fd46488a2acfe7a93fb4f0`, 228 lines, `RESULT=PASS failures=0`, 0 notes)

## 4. Review History
| Round | Date | Reviewer | Ref ID | Tree Ref | Verdict | P0 | P1 (Advisory) | P2 (Advisory) | Open Blockers |
|---:|---|---|---|---|---|---:|---:|---:|---|
| 1 | 2026-12-22 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3A0cf139d5-bfff-4803-9388-dce51eb38314%3Adelegate-task%3Av14-s4-r1-review-20261222` | `5d4d854afa1ddb62d997ba51e941fd5e86a9f61a` | `review_failed` | 1 | 1 | 1 | `V14-S4-R1-01` |
| 2 | 2026-12-22 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3A0cf139d5-bfff-4803-9388-dce51eb38314%3Adelegate-task%3Av14-s4-r2-review-20261222` | `7c8647696d15d7ff688e19936f7be1cc1803ecf4` | `APPROVED` | 0 | 1 | 1 | `[]` |

## 5. Findings & Fix Map

| ID | Severity | Status | Root Cause & Fix Summary | Regression Verification (Shared Public Path) |
|---|---|---|---|---|
| `V14-S4-R1-01` | P0 | Fixed in R2 | Added `HasExtension` in `Draw/GbtCadStyles.cs`; enforced `.ttf`/`.ttc` in `IsTtfAvailable`, `.shx` in `IsShxAvailable`, and strict extension + BigFont pair gating before probing in `TryReuseLegacyStyle`. | All 4 live AutoCAD hosts (`V14-S4-r2-selftest-{2018,2024,2025,2026}.txt`) pass `F6b` (legacy `simplex.shx` + `""` rejected under both lying & host probes, 0 styles added, record untouched), `F6c` (valid legacy TTF reused), and `F6d` (valid legacy SHX+BigFont reused), plus rebuilt `artifacts\v1.4.0\` passes `check-delivery.ps1` `16/16`. |
| `V14-S4-R1-02` | P1 (Advisory) | Logged only (P0-Only) | Advisory memo: headless console tests only; desktop GUI interactive visual check disclosed as untested boundary. | N/A |
| `V14-S4-R1-03` | P2 (Advisory) | Logged only (P0-Only) | Advisory memo: UI tooltip wording. | N/A |
