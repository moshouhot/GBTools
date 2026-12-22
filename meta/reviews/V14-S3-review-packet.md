# Stage Review Packet — V14-S3: Production Frames (Extended Sizes, Smart Box-Fit, PaperSpace Layouts & XData)

- **Stage ID**: `V14-S3`
- **Review Policy**: **v1.4 P0-Only** (`meta/v14_gate_status.json` -> `review_policy.mode = "P0_ONLY"`, validated by `scripts/Test-V14VerdictJson.ps1`). Only real `P0` defects trigger `review_failed` and enter `open_blockers`; `P1` and `P2` are advisory memo-only and MUST be reported honestly in Markdown and JSON (never faked as `0`).
- **Pre-Stage Action Plan**: `.agent/plans/V14-S3-codex-plan.md`
- **Host API Pre-Probe Contract**: `.agent/api-contract-V14-S3.md`
- **Base Ref**: `a88a1c8ec00d706d08eb7f2533f9bfa8965183c7` (`wip(V14-S2)`)
- **Round 1 Tree Ref**: `2abe6f5d8b477b6cc6cc0f941327061c06fc1bd2`
- **Round 2 Tree Ref**: `4140a0cccb604aaafe480e186470619c9f6e884c`
- **Implementer Thread (Hyper-V VM Claude `claude-opus-5-5/medium`)**: `mcp:f9374ed9-4561-41b7-8460-5709f18d4b49` (brand-new thread for `V14-S3`, reused across slices `S3a` -> `S3b` -> `S3c`)

## 1. Stage Scope & Deliverables
1. **Slice S3a — Extended Papers & Pure-Logic Smart Recommendation**:
   - `src/GbtTemplates/GbtCatalog.cs`: preserved `Papers` strictly as 5 base papers (`A4..A0`, keeping `GBTBUILD` at 30×5=150 styles); added `FramePapers` (5 base + 10 extended: `A0+1/4`, `A0+1/2`, `A1+1/4`, `A1+1/2`, `A2+1/2`, `A3×3`, `A3×4`, `A4×3`, `A4×4`, `A4×5` with exact table mm values — `A3×4 = 1189×420`, `A0+1/2 = 1783×841`, `A1+1/2 = 1261×594`), `BasePaper`, CAD-safe `CadKey` (`A0_P1_4`, `A3_X4`, ...), `RecommendedScales`, `TryGetFramePaper`, `GetFramePaper`, `GetBasePaper`, `IsBasePaper`.
   - `src/GbtTemplates/GbtTitleBlockModel.cs` & `src/GbtTemplates/Draw/GbtDrawing.cs`: title block names use `CadKey` (5 base names unchanged; extended names have no `/`, `+`, or `×`); dim style names map back to `GetBasePaper(p).Name`.
   - `src/GbtTemplates/GbtFrameRecommendation.cs`: pure-logic `GbtPaperRect`, dual feasible drawable regions (`AboveTitle`, `LeftOfTitle`, `Full`) avoiding the 180×56 title block, deterministic lexicographic recommendation `TryRecommend`, and `ComputeFrameOrigin`.
   - `tests/GbtTemplates.Tests/ExtendedPaperTests.cs`, `FrameRecommendationTests.cs`, `GbtTemplates.Tests.csproj`.
2. **Slice S3b — Smart Box-Fit (`GBTBOXFIT`), Read-Only Extents & Native `GBTOOLS` XData**:
   - `src/GbtTemplates/Draw/GbtSelectionExtents.cs`: strictly read-only WCS `GeometricExtents` aggregation, explicit `Xline`/`Ray` exclusion, conservative refusal on invalid/erased/wrong-space/viewport entities, never mutates selected entities.
   - `src/GbtTemplates/Draw/GbtFrameRecognition.cs`: frozen 10-entry `GBTOOLS` XData schema v1 on existing outer/inner bottom `Line` anchor (preserving 4 outer + 4 inner `Line` entities, no Polyline/Group migration), `RegAppTable` idempotent registration, strict fresh-transaction `TryRead` with handle + owner + `GBT_TB_*` / `Viewport.Number != 1` validation, legacy unmarked frames untouched.
   - `src/GbtTemplates/GbtCommands.cs` & `src/GbtTemplates/UI/GbtForm.cs`: `GBTBOXFIT` (`CommandFlags.UsePickSet`) and WinForms `"框选智能套框…"` button sharing `RunBoxFit`, extended paper dropdown (width 92 px), `RecommendedScales` list, in-memory `LastBoxFitContext`.
3. **Slice S3c — PaperSpace 1:1 Placement, Optional Native Viewport & End-to-End `GBTSELFTEST`**:
   - `src/GbtTemplates/Draw/GbtFrameSpace.cs`: `ClassifySpace(tileMode, cvport)` (`TileMode` checked first; `FloatingModel` refused without switching spaces), `GbtFramePlacement` separating `settings.Scale` (target `1:N`) from `GeometryScale` (`N` in ModelSpace, `1.0` in PaperSpace), `PlotPaperUnit.Inches` refusal without modifying page setup, `TrySelectViewportRect`, host-verified `CreatePaperViewport` (`CustomScale = 1/N`, `ViewTarget = modelCenter`, `ViewCenter = (0,0)`, `On = true`).
   - `src/GbtTemplates/Draw/GbtDrawing.cs`, `GbtActions.cs`, `GbtCommands.cs`, `UI/GbtForm.cs`: all frame entrypoints (`GBT`, `GBTFRAME`, `ApplyAll`, `GBTQ`, `GBTBOXFIT`) enforce space rules; optional PaperSpace viewport checkbox (default unchecked).
   - `src/GbtTemplates/GbtSelfTestReport.cs`, `GbtSelfTest.cs`, `tests/GbtTemplates.Tests/SelfTestReportTests.cs`: pure-logic `EvaluateFrameIdentityReadback` & `EvaluateViewportReadback` + tests; live `GBTSELFTEST` sections `3a`–`3e` covering extended sizes, box-fit, XData, PaperSpace/viewports, rollback, and SaveAs/ReadDwgFile reopen.

## 2. Out of Scope & High-Risk Boundaries
- No batch printing, no page setup / plotter / `INSUNITS` mutations, no auto-migration of legacy v1.3 frames, no Group wrapper, no minimum rotated bounding box.
- `DIMTIH=1` / `DIMTOH=1` defaults untouched (reserved for `V14-S4` opt-in switch).
- Original `GBTools_国标标注模板_v1.2_*` archives and frozen `meta/gate_status.json` untouched.
- BricsCAD 27 SDK is not installed on host (shared `#if AUTOCAD` source compatibility preserved; binary runtime untested on BricsCAD and disclosed honestly).

## 3. Deterministic Verification Evidence
- Evidence log: `.agent/evidence/V14-S3-r1.log`
- Live AutoCAD 2024 (`net48`) report: `.agent/evidence/V14-S3-selftest-2024.txt` (`run_id=e8b4e8033527496a89e3b79504fc2750`, `RESULT=PASS failures=0`, 156 lines)
- Live AutoCAD 2026 (`net8.0-windows`) report: `.agent/evidence/V14-S3-selftest-2026.txt` (`run_id=37e10523ac284db59529fc016c8b62d1`, `RESULT=PASS failures=0`, 156 lines)
- Dual-TFM build (`scripts/build-all.ps1`): 0 warnings, 0 errors, 0 Autodesk host DLLs leaked.
- Dual-TFM xUnit tests: `2270/2270` PASS (`net48`) and `2270/2270` PASS (`net8.0-windows`).
- `git diff --check`: PASS (0 issues).

## 4. Review History
| Round | Date | Reviewer | Ref ID | Tree Ref | Verdict | P0 | P1 (Advisory) | P2 (Advisory) | Open Blockers |
|---:|---|---|---|---|---|---:|---:|---:|---|
| 1 | 2026-12-22 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3A0cf139d5-bfff-4803-9388-dce51eb38314%3Adelegate-task%3Av14-s3-r1-review-20261222` | `2abe6f5d8b477b6cc6cc0f941327061c06fc1bd2` | `review_failed` | 2 | 1 | 1 | `V14-S3-R1-01`, `V14-S3-R1-02` |
| 2 | 2026-12-22 | codex-gpt/gpt-6.3-astra-medium | `node:delegated-task:command%3Amcp%3A0cf139d5-bfff-4803-9388-dce51eb38314%3Adelegate-task%3Av14-s3-r2-review-20261222` | `4140a0cccb604aaafe480e186470619c9f6e884c` | `APPROVED` | 0 | 1 | 1 | `[]` |

## 5. Findings & Fix Map

### Structural Invariant (Round 2)
1. **Anchor-Bound Frame Identity**: `GbtFrameRecognition.TryRead` verifies geometric & semantic binding against the anchor `Line` and XData `(Paper, Landscape, Scale, IsPaperSpace, HasOuterBorder)`: title block must match `spec.CadKey`, geometry scale `g = isPaperSpace ? 1 : scale`, valid `F01..F10/F12` slot schema, and lie inside THIS anchor's frame envelope (exact inner-bottom-right corner when `!hasOuterBorder`; within `[0, 250] mm` margins of outer envelope when `hasOuterBorder`); viewport requires `isPaperSpace == true`, `CustomScale ≈ 1/scale`, containment inside THIS frame's envelope, and non-overlap with the resolved title block.
2. **Universal Space Guard**: Every public frame execution entrypoint (`GbtActions.Execute` and `GbtDrawing.CreateFrame`) resolves actual space mode BEFORE any database write — `FloatingModel` refuses with zero writes, PaperSpace always uses `GeometryScale = 1.0` & `IsPaperSpace = true`, and ModelSpace uses `GeometryScale = settings.Scale` & `IsPaperSpace = false`.
3. **P0-Only Scope**: Advisory findings `V14-S3-R1-03` (P1) and `V14-S3-R1-04` (P2) are logged as advisories and intentionally NOT expanded into Round 2 scope (per user-approved P0-Only policy).

| ID | Severity | Status | Root Cause & Fix Summary | Regression Verification (Shared Public Path) |
|---|---|---|---|---|
| `V14-S3-R1-01` | P0 | Fixed in R2 | `TryRead` tightened in `Draw/GbtFrameRecognition.cs` with anchor space/geometry check, `CadKey` + scale + `F01..F10/F12` slot verification, anchor-envelope & margin containment, viewport `isPaperSpace` + `CustomScale=1/N` + containment + title-block non-overlap. | Live AutoCAD 2024 & 2026 `GBTSELFTEST` (`V14-S3-r2-selftest-2024/2026.txt`): same-space A3->A3×4, A3->adjacent A3, and 1:50->1:2.5 viewport swaps rejected; `_v3_1` conflict backoff, GB4, no-title, no-viewport, and SaveAs/reopen PASS. |
| `V14-S3-R1-02` | P0 | Fixed in R2 | `GbtActions.Execute` resolves active placement before `StartTransaction()` when `framePlacement == null`; 4-arg `GbtDrawing.CreateFrame` checks ModelSpace vs PaperSpace BTR + `IsFloatingModelOnDatabase`. | Live AutoCAD 2024 & 2026 `GBTSELFTEST`: public 4-arg `GbtActions.Execute` & `CreateFrame` verified in Model (`21000×14850`, scale 50, `IsPaperSpace=false`) and Paper (`420×297`, scale 1, `IsPaperSpace=true`, `F05=1:50`); live AutoCAD 2026 `FloatingModel` refusal verified with 0 entities / 0 dimstyles written. |
| `V14-S3-R1-03` | P1 (Advisory) | Logged only (P0-Only) | Advisory memo; not modified under P0-Only policy. | N/A |
| `V14-S3-R1-04` | P2 (Advisory) | Logged only (P0-Only) | Advisory memo; not modified under P0-Only policy. | N/A |

