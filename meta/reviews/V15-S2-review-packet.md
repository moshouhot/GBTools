# Stage Review Packet — V15-S2: 3-Layer Attribute Mapping Engine, Custom DWG Frames/Symbols/Thumbnails, and Legacy Frame Picker Wizard

- **Stage ID**: `V15-S2`
- **Review Policy**: **v1.5 P0-Only** (`meta/v15_gate_status.json` -> `review_policy.mode = "P0_ONLY"`, validated by `scripts/Test-V14VerdictJson.ps1` & `scripts/Test-V14GateStatus.ps1`). Only real `P0` defects trigger `review_failed` and enter `open_blockers`; `P1` and `P2` are advisory memo-only and MUST be reported honestly in Markdown and JSON (never faked as `0`).
- **Pre-Stage Action Plan**: `.agent/plans/V15-S2-codex-plan.md`
- **Verified Host CAD API Contract**: `.agent/api-contract-V15-S2.md` (AutoCAD 2024 `net48` + AutoCAD 2026 `net8.0-windows` probes P-A..P-G)
- **Base Ref**: `99257c053bb2dee2eebea857362b0fe0def5cc31`
- **Round 1 Tree Ref**: `ed6bce1a3d738896a2427501c1f1b7dc4eb428b3`
- **Implementer Provenance**:
  - Slices `V15-S2a` (complete) & `V15-S2b` (all production code): Hyper-V VM Claude (`claude-opus-5-5/medium`), thread `mcp:f8a4f153-8e84-4ff1-aed2-af699e8613b1` (hit upstream quota limit before `GbtPackResourceTests.cs`).
  - Remaining `V15-S2b` unit tests (`GbtPackResourceTests.cs`) + `V15-S2c` + `V15-S2d`: Completed by Gemini Neon High controller (`gemini` family) under explicit user Option A authorization recorded in `meta/v15_gate_status.json` -> `stages.V15-S2.human_approval_records[]`.
  - Independent Cross-Model Reviewer: Host Codex (`codex / gpt-6.3-astra / medium`, `gpt` family — strictly heterogeneous from both `claude` and `gemini`, zero self-approval).

## 1. Stage Scope & Deliverables
1. **Slice V15-S2a — 3-Layer Attribute Mapping Kernel & V1/V2 Protocol**:
   - `src/GbtTemplates/GbtAttributeMapping.cs`: pure-BCL 3-layer engine (`GbtAttributeSample`, `GbtBlockSnapshot`, `GbtSemanticFieldDef`, `GbtBlockMatcher`, `GbtMappingRule`, `GbtFieldBinding`, `GbtMappingResult`, `GbtSemanticFields` with fixed 17 standard keys + custom fields, `GbtAttributeMapping` with exact -> wildcard -> native `GBT_TB_*` GEN/GB4 slot semantics -> built-in legacy -> characteristic `allTags`, deterministic conflict/ambiguity detection, fail-closed `TryBuildWrites`). Preserves native GB4 `F04=Approver` / `F08=DrawingNo` / `F09=Scale` and per-discipline GEN slots without touching `Draw/GbtFrameRecognition.cs`.
   - `src/GbtTemplates/GbtMappingJson.cs`: strict V1 backward-compatible + V2 `titleblocks.json` parser via shared `GbtJson.TryParsePackObject`, plus canonical standalone V2 rule serializer (`TrySerializeStandaloneRule`) that strips sample values and re-parses through the shared parser before returning.
   - `src/GbtTemplates/GbtStandardPack.cs`, `GbtPackLoader.cs`: integrated mapping rules, custom fields, symbol refs, and V1/V2 parsing into pack loading without breaking any V15-S1 contract.
2. **Slice V15-S2b — Final Snapshot Root Binding, Verified Resource Service & Non-Destructive DWG Importer**:
   - `src/GbtTemplates/GbtStandardPack.cs`, `GbtPackCache.cs`, `GbtPackCommands.cs`: immutable `SnapshotRoot` bound exclusively by `GbtPackCache` across all 4 local-snapshot paths (`TryLoadSnapshot`, normal `Updated` publish, concurrent-publish winner reload, and `previousSnapshotId` fallback); `CreateBuiltin()` and direct `GbtPackLoader.TryLoad(source)` keep `SnapshotRoot == null`.
   - `src/GbtTemplates/GbtPackResources.cs`: pure-BCL resource catalog (`Frames`, `Symbols`, `Thumbnails` combining metadata + manifest-only `.dwg`/`.png`) and fail-closed `TryResolveResource` / `TryReadThumbnail` / `TryReadThumbnailByPath` enforcing verified local `SnapshotRoot`, manifest declaration, kind/directory/extension match, size caps, live SHA-256 verification, PNG signature, and single shared-read handle closed before return (zero file lock, zero UNC/source fallback).
   - `src/GbtTemplates/Draw/GbtExternalBlock.cs`: non-destructive external DWG importer strictly implementing `.agent/api-contract-V15-S2.md` P-A/P-B/P-D/P-E — side DB `ReadDwgFile` + `CloseInput(true)`, full preflight scan rejecting `ProxyEntity`/`ProxyObject`/`RasterImage`/`UnderlayReference`/XRef & empty ModelSpace BEFORE touching target DB, preflight semantic write plan, conflict-backoff naming (`GBT_EXT_FRAME_*` / `GBT_EXT_SYM_*`, never `GBT_TB_*`), `WblockCloneObjects` + `DuplicateRecordCloning.MangleName`, post-clone proxy check, transformed attribute instantiation (`SetAttributeFromBlock` + `AdjustAlignment`, skipping `Constant`), and explicit erase cleanup on failure (survives side-DB `Abort` behavior).
3. **Slice V15-S2c — Read-Only Block Reader, Mapping Wizard, Resource Browser & Commands**:
   - `src/GbtTemplates/GbtMappingWizardCore.cs`: pure-BCL wizard core (`IsHeadlessHost`, `SuggestRuleId`, `SuggestMatchBlockName` preferring effective name over anonymous `*U...`, `TryBuildAndSerializeRule` blocking duplicate tag bindings / empty mappings / invalid IDs, `IsPathInsideProtectedCache` blocking writes into active snapshot/cache, `BuildSemanticValuesFromSettings`).
   - `src/GbtTemplates/Draw/GbtBlockReader.cs`: strictly read-only CAD reader extracting effective/actual block names, `AttributeDefinition`s and `AttributeReference`s (preserving empty reference values over definition defaults, constant flags, and duplicate tags) with zero CAD objects leaked to UI.
   - `src/GbtTemplates/UI/GbtMappingForm.cs`, `UI/GbtPackResourceForm.cs`: lightweight WinForms dialogs for `GBTMAP` (interactive mapping table + JSON export) and `GBTRESOURCE` (enterprise frame/symbol browser + lock-free `MemoryStream` -> independent `System.Drawing.Bitmap` PNG preview with proper disposal).
   - `src/GbtTemplates/GbtCommands.cs`, `GbtCommands.Mapping.cs`: `partial class GbtCommands` registering `[CommandMethod("GBTMAP")]`, `[CommandMethod("GBTRESOURCE")]`, and updated `GBTHELP`, with headless guards for `accoreconsole.exe`.
4. **Slice V15-S2d — Live AutoCAD Self-Test Section 10**:
   - `src/GbtTemplates/GbtSelfTest.cs`, `GbtSelfTest.Mapping.cs`: `partial class GbtSelfTest` adding Section `10 attribute mapping and external DWG resources` (`MAP-01`..`MAP-08`) with isolated temp pack/cache, real synthetic frame/symbol DWGs + PNGs, offline recovery after source move, legacy block reading, native GB4/GEN slot checks, exact/wildcard/characteristic/ambiguous mapping, non-origin scaled/rotated + paper-space frame insertion, conflict backoff preserving existing block/layer/nested block, symbol + forced-failure cleanup, lock-free PNG + tampered DWG fail-closed check, wizard export round-trip without sample leakage, and `SaveAs` + `Dispose` + `ReadDwgFile` persistence readback.

## 2. Out of Scope & High-Risk Boundaries
- Deferred to `V15-S3`: standalone Standard Pack Studio (`tools/`), Excel import/export, `.gbtpack` packaging, installer `--pack` binding.
- Deferred to `V15-S4` / `v2.0`: AutoCAD native Ribbon, WPF dockable `PaletteSet`, `GBTCHECK` compliance executor.
- High-risk gates strictly respected: `Draw/GbtFrameRecognition.cs` untouched; default `DIMTIH=1`/`DIMTOH=1` preserved; frozen `meta/gate_status.json` & `meta/v14_gate_status.json` untouched; original v1.2 archives untouched; no batch printing; no live HKCU AutoCAD registry writes; no `git push`.
- Untested environment boundaries disclosed honestly:
  - BricsCAD 27 binary (no SDK on host; `#if AUTOCAD ... #else ...` preserved).
  - Real third-party ARX Proxy binary DWG and authored dynamic block DWG sample (API compiled & verified on 2024/2026; native zero-proxy positive controls + anonymous/standard block tests verified).
  - Interactive Windows desktop `acad.exe` modal click-through of `GbtMappingForm` / `GbtPackResourceForm` (headless `accoreconsole.exe` safety + pure-BCL wizard core tests + full CAD DB live tests verified).

## 3. Deterministic Verification Evidence
- Evidence snapshot log: `.agent/evidence/V15-S2-r1.log` (`tree_ref = ed6bce1a3d738896a2427501c1f1b7dc4eb428b3`, all 22 changed files `bom=false`, `has_cr=false`, `raw_equals_lf=true`).
- `dotnet build src/GbtTemplates/GbtTemplates.csproj -c Release`: **0 warnings, 0 errors** (`net48` + `net8.0-windows`); `bin/AutoCAD/net48` contains only `GbtTemplates.AutoCAD.{dll,pdb}`, `bin/AutoCAD/net8.0-windows` contains only `GbtTemplates.AutoCAD.{dll,pdb,deps.json,runtimeconfig.json}` (0 leaked Autodesk/third-party DLLs).
- `dotnet test tests/GbtTemplates.Tests/GbtTemplates.Tests.csproj -c Release`: **2,645 / 2,645 PASS** (`net8.0-windows`) & **2,645 / 2,645 PASS** (`net48`), 0 failures, 0 skipped (+68 new V15-S2 tests over S1 2,577 baseline: 48 S2a + 13 S2b + 7 S2c).
- Live AutoCAD 2024 (`net48`) `accoreconsole.exe`: `.agent/evidence/V15-S2-selftest-2024.txt` & `.agent/evidence/V15-S2-console-2024.log` — `EXIT=0`, Sections 0–10 (including `PACK-01`..`PACK-08` & `MAP-01`..`MAP-08`) `RESULT=PASS failures=0`, `GBTMAP`/`GBTRESOURCE` headless guards & `GBTHELP` verified cleanly.
- Live AutoCAD 2026 (`net8.0-windows`) `accoreconsole.exe`: `.agent/evidence/V15-S2-selftest-2026.txt` & `.agent/evidence/V15-S2-console-2026.log` — `EXIT=0`, Sections 0–10 `RESULT=PASS failures=0`, `GBTMAP`/`GBTRESOURCE` headless guards & `GBTHELP` verified cleanly.
- `git diff --check`: PASS (exit 0).
- `scripts/Test-V14GateStatus.ps1 -GateStatusPath meta/v15_gate_status.json -LocalProfilePath .agent/reviewer-profile.md -StrictProfileVersion`: PASS.

## 4. Review History
| Round | Date | Reviewer | Ref ID | Tree Ref | Verdict | P0 | P1 (Advisory) | P2 (Advisory) | Open Blockers |
|---:|---|---|---|---|---|---:|---:|---:|---|
| 1 | 2026-12-22 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3Aa93943d3-7b27-45d5-9973-1f2af61abbb2%3Adelegate-task%3Af8e891b8-1b49-42a4-89a2-090ac9083819` | `ed6bce1a3d738896a2427501c1f1b7dc4eb428b3` | `APPROVED` | 0 | 3 | 1 | `[]` |

## 5. Advisory Memo Findings (P0-Only Policy — Logged Honestly, Non-Blocking)
| ID | Severity | Location | Summary |
|---|---|---|---|
| `V15-S2-R1-01` | P1 (Advisory) | `src/GbtTemplates/GbtAttributeMapping.cs:398-401` | Combined `exactNames`/`patterns`/`allTags` selector applies `HasAllTags` as a pre-filter rather than tiered fallback; covered by existing A03 test, manual binding unaffected. |
| `V15-S2-R1-02` | P1 (Advisory) | `src/GbtTemplates/UI/GbtPackResourceForm.cs:42,228-230,261-264` | Pre-filled `Discipline` cell uses working settings discipline even when selecting a frame bound to another discipline (editable in UI before insert). |
| `V15-S2-R1-03` | P1 (Advisory) | `src/GbtTemplates/GbtSelfTest.Mapping.cs:291-323` | `MAP-06` forced-failure cleanup assertion checks `GBT_EXT_` top-level prefix and ModelSpace references, not `$1$SYM_INNER` nested block names separately. |
| `V15-S2-R1-04` | P2 (Advisory) | `src/GbtTemplates/UI/GbtPackResourceForm.cs:55-58` | Initial radio check triggers `PopulateList()` before explicit constructor call. |
