# Stage Review Packet — V14-S1

- **Stage ID**: `V14-S1`
- **Title**: Enterprise Dual-Entry AutoCAD 2015–2026 Installer (`GBTools安装器.exe`)
- **Review Tier**: `standard`
- **Review Policy**: `P0_ONLY` (user-approved fast progression: only `P0` blocks; `P1`/`P2` recorded honestly as non-blocking memos; validated via `scripts/Test-V14VerdictJson.ps1`)
- **Stage Baseline (`base_ref`)**: `064963fd6c41245356afb9540fa3860ce6add88b`
- **Pre-Stage Codex Action Plan**: `.agent/plans/v14-codex-action-plan.md`
- **Host Pre-Probe Contract**: `.agent/api-contract-V14-S1.md`
- **Gate Status File**: `meta/v14_gate_status.json` (`meta/gate_status.json` frozen at v1.3.0)

## 1. Scope & Out of Scope
- **In Scope**:
  - `V14-S1a1`: Installer `.csproj` (WPF `net48` x64 WinExe), `payload.json` (12 explicit AutoCAD 2015–2026 series), read-only HKLM/HKCU 64-bit discovery (standard + vertical + multi-language), read-only PE/CLR + `IMetaDataDispenser` metadata inspection (`Name`, `Version`, `TargetFrameworkAttribute`), `info` & `list` English JSON CLI, xUnit tests.
  - `V14-S1a2`: `IRegistryStore` (`NativeRegistryStore` + `FileRegistryStore`), full-fidelity registry tree snapshot, atomic `InstallerState` (`%LOCALAPPDATA%\GBToolsInstaller\`), transactional `InstallerService` (install/update/conflict-backup/uninstall/recover with transaction ID).
  - `V14-S1a3`: Full English JSON CLI (`info`, `list`, `install [--apply] [--replace]`, `uninstall [--apply]`, `recover --apply`, `--demo-dir <dir> demo-init`), exit codes `0/1/2/130`, isolated demo tests.
  - `V14-S1b`: Chinese WPF `MainWindow`, `app.manifest`, `scripts/build-installer.ps1`, `installer/tests/check-delivery.ps1`, `installer/README.md`, end-to-end delivery verification.
- **Out of Scope**:
  - Modifying plugin CAD business logic (`src/GbtTemplates/`), BricsCAD installer, `--pack` option (deferred to `v1.5-S3`), batch printing, modifying `meta/gate_status.json` or v1.2 legacy archives, modifying live user AutoCAD registry without explicit approval.

## 2. Deterministic Verification Evidence
- Evidence log: `.agent/evidence/V14-S1-r1.log`
- `tree_ref`: `05ec28394ccc8874acc28136b4c780f9a28b40df`
- G2 (`dotnet build installer\src\GBToolsInstaller.csproj -c Release -p:Platform=x64` & `dotnet test installer\tests\GBToolsInstaller.Tests.csproj -c Release -p:Platform=x64`): **PASS** (0 warnings, 0 errors; **71/71 xUnit** incl. STA WPF tests)
- G3 (`scripts\build-installer.ps1` & `installer\tests\check-delivery.ps1 -ExePath artifacts\v1.4.0\GBTools安装器.exe`): **PASS** (exact 3-file staged delivery; **15/15** delivery checks I01–I12, I14, I15, I17)
- G1 (`scripts\build-all.ps1`): **PASS** (0 warnings, 0 errors; **1755/1755 `net8.0` + 1755/1755 `net48`**)
- Staged DLL real AutoCAD load check (`accoreconsole.exe`): AutoCAD 2024 (`net48`) PASS (rc=0), AutoCAD 2026 (`net8.0-windows`) PASS (rc=0)
- `git diff --check`: **PASS** (`meta/gate_status.json`, `src/GbtTemplates/**`, and v1.2 legacy archives untouched)
- Disclosure: Live user HKCU AutoCAD registry was not mutated (high-risk gate); all install/uninstall/recover verification ran via isolated `--demo-dir` / `FileRegistryStore`.
- **Round 2 Re-Verification** (`.agent/evidence/V14-S1-r2.log`, `prev_round_ref`: `05ec28394ccc8874acc28136b4c780f9a28b40df`, `tree_ref`: `29eb687363de37203140adbc05ca5c241c4b2439`):
  - G2: 0w/0e, **88/88 xUnit PASS** (+17 regression tests closing `V14-S1-R1-01/02/03`)
  - G3: `build-installer.ps1` PASS + `check-delivery.ps1` **15/15 PASS**
  - Live EXE negative control `GBTools安装器.exe --demo-dir "   "`: ExitCode `2` (`invalid_arguments`, zero live registry access)
  - `git diff --check`: **PASS**

## 3. Sub-Slice Progress
- [x] `V14-S1a1`: Skeleton, 12-series discovery, read-only PE/CLR metadata inspection, `info`/`list` CLI, xUnit tests (build 0w/0e, 24/24 xUnit PASS, standalone EXE `info`/`list` verified on 7 host CADs)
- [x] `V14-S1a2`: Registry stores, state, transactional install/uninstall/recover, xUnit tests (build 0w/0e, 39/39 xUnit PASS)
- [x] `V14-S1a3`: Full JSON CLI, `demo-init`, end-to-end isolated CLI tests (build 0w/0e, 69/69 xUnit PASS, real EXE 6/6 demo CLI smoke PASS)
- [x] `V14-S1b`: Chinese WPF UI, `scripts/build-installer.ps1`, `installer/tests/check-delivery.ps1`, `installer/README.md` (build 0w/0e, 71/71 xUnit PASS, 15/15 delivery PASS, AutoCAD 2024/2026 staged DLL load PASS)

## 4. Review History
| Round | Date | Reviewer | Ref ID | Tree Ref | Verdict | P0 / P1 / P2 | Open Blockers |
|---|---|---|---|---|---|---|---|
| 1 | 2026-12-22 | `codex-gpt/gpt-6.3-astra-medium` | `node:delegated-task:command%3Amcp%3A10efb9ca-b71e-4b11-a2ab-b32a6ae03d2b%3Adelegate-task%3A3e4c1fb0-69b7-445f-a036-7b4579812139` | `05ec28394ccc8874acc28136b4c780f9a28b40df` | `review_failed` | `3 / 0 / 1` | `V14-S1-R1-01`, `V14-S1-R1-02`, `V14-S1-R1-03` |
| 2 | 2026-12-22 | `codex-gpt/gpt-6.3-astra-medium` | `node:delegated-task:command%3Amcp%3A10efb9ca-b71e-4b11-a2ab-b32a6ae03d2b%3Adelegate-task%3Ad8272d56-ffc5-4835-89e8-75a9f1bcfd83` | `29eb687363de37203140adbc05ca5c241c4b2439` | `APPROVED` | `0 / 0 / 1` | *(none; `V14-S1-R2-01` P2 memo)* |

## 5. Findings (P0 Blockers & P1/P2 Memos)
| ID | Severity | Location | Finding | Pass Condition |
|---|---|---|---|---|
| `V14-S1-R1-01` | **P0** | `Program.cs:25-26`, `InstallerService.cs:22-25`, `MainWindow.xaml.cs:29-44` | GUI `--demo-dir " "` whitespace path falls back to `null` -> live `NativeRegistryStore` | Explicit `--demo-dir` with empty/whitespace/invalid path MUST fail closed before instantiating any registry store or discovery |
| `V14-S1-R1-02` | **P0** | `InstallerService.cs:325-387` | Recovery `FindForeign` only checks extra items in `live`, missing external deletion of keys/values/subkeys that exist in BOTH `Before` and `After` | Bidirectional check rejects missing key/value/subkey that exists in both `Before` and `After` (zero writes, keep `pending.json`) |
| `V14-S1-R1-03` | **P0** | `MainWindow.xaml.cs:73-89`, `InstallerService.cs:109-150,240-251` | Replacing a receipted `drift` item overwrites external data `D` while keeping `Original=rec.Original`, losing `D` despite backup promise | Refuse replacing receipted `drift` items (both install and uninstall); allow `--replace` / GUI confirm ONLY on unreceipted `conflict` items; keep `A->B->C->A` intact |
| `V14-S1-R1-04` | P2 (memo) | `.agent/evidence/V14-S1-r1.log:43-46` | 7-line diff stat discrepancy from `AGENTS.md` | Memo only (non-blocking) |

## 6. Fix Map & Structural Invariants
**Structural Invariant (≤ 5 lines)**:
1. Explicit `--demo-dir` is never coerced to live mode; invalid/blank demo paths fail closed before store creation.
2. Uncommitted transaction recovery never overwrites external additions OR external deletions (any key/value/subkey present in both `Before` and `After` must still exist in `live`).
3. Receipted `drift` is strictly non-replaceable (refused on both install and uninstall); only unreceipted `conflict` may be replaced with explicit `replace=true` and full `Original` backup.

| Finding ID | Planned Fix | Regression Tests (Shared Public Entrypoint) |
|---|---|---|
| `V14-S1-R1-01` | Shared `Program.TryParseGuiLaunch` / `InstallerService` fail-closed validation on explicit `--demo-dir` (reject empty, whitespace, invalid path chars, file-not-dir) | `CommandLineTests` / `Program` startup parser positive (`""` no-arg -> live, valid `--demo-dir` -> demo) & negative (`--demo-dir ""`, `--demo-dir "   "`, `--demo-dir "bad|path"`) |
| `V14-S1-R1-02` | Bidirectional `ValidateRecoverableState(before, after, live)` rejecting missing key (`before!=null && after!=null && live==null`) and missing common values/subkeys present in both `Before` and `After` | `TransactionTests`: `PlanRecover` & `ApplyRecover` negative controls for external full-key deletion and external common-value/subkey deletion (refuse, zero writes, keep `pending.json`), plus existing positive controls |
| `V14-S1-R1-03` | Separate `drift` from `conflict` in `InstallerService.PlanInstall`/`ApplyInstall` and `MainWindow.xaml.cs`: `drift` always blocked even with `replace=true`; only `conflict` prompts for replace | `TransactionTests` & `CommandLineTests`: `install B -> external D -> install C (with and without replace=true) -> blocked, D preserved`; `A->B->C->uninstall=>A` still passes |
