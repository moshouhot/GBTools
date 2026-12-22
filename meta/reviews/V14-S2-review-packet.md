# Stage Review Packet — V14-S2

- **Stage ID**: `V14-S2`
- **Title**: Attribute-Based Symbols and Auto-Increment Sequence Insertion
- **Review Tier**: `standard`
- **Review Policy**: `P0_ONLY` (only `P0` blocks; `P1`/`P2` recorded honestly as non-blocking memos; validated via `scripts/Test-V14VerdictJson.ps1`)
- **Stage Baseline (`base_ref`)**: `394a22ad479cb9b2bb617e4bf492fbc08c394edd`
- **Pre-Stage Codex Action Plan**: `.agent/plans/V14-S2-codex-plan.md`
- **Gate Status File**: `meta/v14_gate_status.json` (`meta/gate_status.json` frozen at v1.3.0)

## 1. Scope & Out of Scope
- **In Scope**:
  - `V14-S2a`: Pure-logic `GbtSymbolAttribute` model in `GbtSymbolGeometry.cs` (17 `_v3` attribute symbols, 21 attributes, 9 incrementable slots; 2 fixed-text `_v1` symbols `north`/`centerline`; 15 pure-geometry symbols: 13 `_v1` + 2 `_v2` `valve`/`sprinkler`), `GbtSequence.cs` (`TryIncrement`, `CreateValues`, `NextValues`), dual-TFM xUnit tests (`SymbolGeometryTests.cs`, `SequenceTests.cs`).
  - `V14-S2b`: Native CAD `AttributeDefinition` + `AttributeReference` creation in `Draw/GbtDrawing.cs`, `_v3` incompatible-block detection & `_v3_1` safe backoff (preserving `_v1`/`_v2` legacy blocks untouched), single-point transactional continuous insertion loop in `GbtActions.cs`/`GbtCommands.cs` (increment ONLY after `Transaction.Commit()` succeeds; Esc/Enter ends cleanly keeping committed instances; never touches `LastAppliedFrame`/`LastAppliedDimStyle`), WinForms symbol attribute editor & continuous/auto-increment toggles in `UI/GbtForm.cs`, upgraded `GbtSelfTest.cs` committed readback + AutoCAD 2024 & 2026 `accoreconsole.exe` verification.
- **Out of Scope**:
  - Extended paper sizes / smart frame fit / PaperSpace layouts (`V14-S3`), `DIMTIH`/`DIMTOH` switch / SHX fonts / layer catalog (`V14-S4`), installer changes (`V14-S1`), migrating legacy DWG `_v1`/`_v2` blocks, persisting per-symbol attribute drafts in `settings.json`, modifying `meta/gate_status.json` or v1.2 archives.

## 2. Deterministic Verification Evidence
- Evidence log: `.agent/evidence/V14-S2-r1.log`
- `tree_ref`: `8ac089c7f6b335d102b62b01bd83622fe2cf810a`
- G1 (`scripts\build-all.ps1`): **PASS** (0 warnings, 0 errors; **1921/1921 `net8.0-windows` + 1921/1921 `net48`**; zero leaked Autodesk DLLs)
- G4 Live AutoCAD `accoreconsole.exe` `GBTSELFTEST`:
  - AutoCAD 2024 (`net48`): **PASS** (`run_id=c626f0a18e1e4508b4644662fa09de6a`, `RESULT=PASS failures=0`, saved `.agent/evidence/V14-S2-selftest-2024.txt`)
  - AutoCAD 2026 (`net8.0-windows`): **PASS** (`run_id=2c8fa60333204023b4e43ffd528b4b9f`, `RESULT=PASS failures=0`, saved `.agent/evidence/V14-S2-selftest-2026.txt`)
- `git diff --check`: **PASS** (all 12 files LF + no BOM; `meta/gate_status.json`, `installer/**`, and v1.2 archives untouched)
- Disclosure: Headless `accoreconsole.exe` does not exercise WinForms interactive clicks; BricsCAD 27 binary unverified locally (`#if AUTOCAD` preserved).
- **Round 2 Re-Verification** (`.agent/evidence/V14-S2-r2.log`, `prev_round_ref`: `8ac089c7f6b335d102b62b01bd83622fe2cf810a`, `tree_ref`: `4a5aec25b7a32c29d917514466c40abc35fc69d1`):
  - G1: 0w/0e, **1921/1921 `net8.0-windows` + 1921/1921 `net48` PASS**
  - G4 AutoCAD 2024 (`net48`): **PASS** (`run_id=b02a3141709d43c88f69b3d214179721`, `RESULT=PASS failures=0`, `.agent/evidence/V14-S2-r2-selftest-2024.txt`)
  - G4 AutoCAD 2026 (`net8.0-windows`): **PASS** (`run_id=2b4c7c9f4b6348ebb947a54cfb533060`, `RESULT=PASS failures=0`, `.agent/evidence/V14-S2-r2-selftest-2026.txt`)
  - All 5 new `R1-01` Z-drift backoff + normal reuse readback checks PASS on both hosts.

## 3. Sub-Slice Progress
- [x] `V14-S2a`: Pure-logic 17/21/9 attribute model, `GbtSequence`, dual-TFM xUnit tests (build 0w/0e, 1921/1921 `net8.0` + 1921/1921 `net48` PASS)
- [x] `V14-S2b`: CAD attribute blocks, `_v3_1` backoff, continuous insertion, WinForms UI, `GbtSelfTest`, AutoCAD 2024/2026 live verification (build 0w/0e, 1921×2 xUnit PASS, AutoCAD 2024 & 2026 `GBTSELFTEST` 0 failures)

## 4. Review History
| Round | Date | Reviewer | Ref ID | Tree Ref | Verdict | P0 / P1 / P2 | Open Blockers |
|---|---|---|---|---|---|---|---|
| 1 | 2026-12-22 | `codex-gpt/gpt-6.3-astra-medium` | `node:delegated-task:command%3Amcp%3A10efb9ca-b71e-4b11-a2ab-b32a6ae03d2b%3Adelegate-task%3A02fb52a0-5be1-40d0-87ef-0f0927268b07` | `8ac089c7f6b335d102b62b01bd83622fe2cf810a` | `review_failed` | `1 / 0 / 1` | `V14-S2-R1-01` |
| 2 | 2026-12-22 | `codex-gpt/gpt-6.3-astra-medium` | `node:delegated-task:command%3Amcp%3A10efb9ca-b71e-4b11-a2ab-b32a6ae03d2b%3Adelegate-task%3Ae9eb5c2b-857a-495e-a254-b1a73b508f83` | `4a5aec25b7a32c29d917514466c40abc35fc69d1` | `APPROVED` | `0 / 0 / 0` | *(none)* |

## 5. Findings (P0 Blockers & P1/P2 Memos)
| ID | Severity | Location | Finding | Pass Condition |
|---|---|---|---|---|
| `V14-S2-R1-01` | **P0** | `Draw/GbtDrawing.cs:615,664-676,728,786-794` | `SymNear(Point3d, double, double)` checks only X and Y, ignoring Z; a pre-existing `_v3` block with identical XY/Tags/defaults/geometry except Z=10 on an attribute anchor is wrongly reused and produces 3D Z drift on scaled insertion | Check full XYZ (`Z == 0`) on all attribute anchors and geometry points in `SymbolDefinitionMatches`; add live `GbtSelfTest` negative control through public `InsertSymbol` verifying Z-drifted `_v3` is untouched, first insert backs off to `_v3_1`, second reuses `_v3_1`, and committed attribute + geometry XYZ match exact Z=0 |
| `V14-S2-R1-02` | P2 (memo) | `.agent/evidence/V14-S2-r1.log:37` | 7-line diff stat timing delta | Memo only (non-blocking) |

## 6. Fix Map & Structural Invariants
| Finding ID | Planned Fix | Regression Tests (Shared Public Entrypoint) |
|---|---|---|
| `V14-S2-R1-01` | Update `SymNear(Point3d p, double x, double y)` in `Draw/GbtDrawing.cs` to verify `SymNear(p.X, x) && SymNear(p.Y, y) && SymNear(p.Z, 0.0)` (also ensure `Circle.Normal` / `Arc.Normal` aligns with `ZAxis`) | `GbtSelfTest.cs`: pre-seed Z-drifted `GBT_SYM_DATUM_v3` (identical lines/Tag/Prompt/Default/Height/XY except `AlignmentPoint=(3,3,10)`), call public `GbtDrawing.InsertSymbol` twice at `(100,200,0)` scale 2, verify original `GBT_SYM_DATUM_v3` untouched (Z=10), both refs resolve to & reuse `GBT_SYM_DATUM_v3_1` with exact committed `AlignmentPoint=(106,206,0)` and geometry `Z=0`; plus existing normal reuse positive control |
