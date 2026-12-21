# S4 设计契约与独立审查包（DimStyle & Batch Command Semantics）

## 1. 阶段状态与边界声明

- **当前阶段**：`S4`（DimStyle & Batch Command Semantics）
- **状态机当前值**：`promotion_allowed`（`independent_review_approved = true`）
- **状态真相文件**：`meta/gate_status.json`
- **审查引擎配置源**：`.agent/reviewer-profile.md`
- **阶段 Diff 基线（`base_ref`）**：`4f874ec32c6ce5122058ee6af12f85c51103c6bf`
- **本轮树快照（`tree_ref`）**：以本轮证据日志 `.agent/evidence/S4-r1.log` 及委派简报为准
- **本阶段高风险闸门（`high_risk_gates`）**：`[]`（已核验 `record.Dimtih = true; record.Dimtoh = true;` 默认值未改变，未触碰高风险人工闸门）
- **本阶段范围内（In Scope）**：
  - `GB-09`：`GBTRESTYLE` / `GBTRESTYLEALL` 通过 `ResolveDimStyleForRestyle` 直接复用已有同名标注样式（不覆写既有定义，缺失时才以 `SetDimStyleCurrent=false` 创建）；当 0 个可修改标注时零数据库写入且绝不修改 `db.Dimstyle` 或样式表。
  - `GB-10`：`[CommandMethod("GBTRESTYLE", CommandFlags.UsePickSet)]` 支持先选后命令（`SelectImplied`）；按 `OpenMode.ForRead` 先检查对象类型与图层锁定状态，仅对未锁定图层上的 `Dimension` 执行 `UpgradeOpen()`，非标注对象及锁定图层标注平滑跳过且不中断批处理。
  - `GB-11`：`GBTBUILD` 及界面“一键建全部行业样式”默认非破坏式补建缺失的 `GBT-行业-图幅` 样式，保留已有自定义 `GBT-*` 样式不被覆盖，不改当前标注样式，并向用户明确报告新建与保留数量。
  - `GB-12`：新增 `GbtSettings.DimSuppressTrailingZeros`（默认 `true` => `DIMZIN=8`，`false` => `DIMZIN=0` 保留尾零如 `25.00`），贯通 `GbtValidation.ResolveDimZin`、`ApplyDimStyle`、WinForms 标注样式页复选框与说明、`GbtJson` / `GbtStateStore` 双 TFM 持久化与 `README.md`。
  - `GB-16`：修正 `Draw/GbtDrawing.cs` 中 `record.Dimtih = true; record.Dimtoh = true;` 误导注释（明确标注为 horizontal text），严格保持默认 `true` 值不变。
- **明确不做（Out of Scope，禁止审查员以此阻塞）**：
  - `GB-14` / `GB-20`（归 S5：符号几何修复与预览精度）、`GB-15`（归 S6：自检升级、四版本真机验收与文档收尾）、BricsCAD 27 本机二进制实测。

## 2. 设计与实现摘要（Design & Contract）

- **核心模块与文件**：
  - `src/GbtTemplates/GbtSettings.cs` & `GbtValidation.cs` & `GbtTitleBlockModel.cs`：新增 `DimSuppressTrailingZeros`（默认 `true`，`Clone()` 拷贝，`LoadDimPreset` 重置为 `true`）、`ResolveDimZin(bool)`（`8`/`0`）及共享消息格式化函数 `FormatBuildAllMessage` / `FormatRestyleMessage`。
  - `src/GbtTemplates/Draw/GbtDrawing.cs`：新增 `ResolveDimStyleForRestyle`（已有直接返回，缺失以 `SetDimStyleCurrent=false` 创建）；重构 `BuildAllDimStyles(..., out int skippedExisting, bool overwriteExisting = false)` 默认跳过已存在 `GBT-*` 样式；`ApplyDimStyle` 改为调用 `GbtValidation.ResolveDimZin(s.DimSuppressTrailingZeros)`；修正 `Dimtih`/`Dimtoh` 注释并保持 `true` 不变。
  - `src/GbtTemplates/GbtCommands.cs` & `GbtActions.cs`：`GBTRESTYLE` 增加 `CommandFlags.UsePickSet`；`GBTRESTYLE` / `GBTRESTYLEALL` 采用先 `OpenMode.ForRead` 收集未锁定 `Dimension` 的两阶段流程，0 可修改标注时不提交任何写入；`GBTBUILD` 与 `GbtAction.BuildAllDimStyles` 调用非覆写模式并在 `tr.Commit()` 后记录日志。
  - `src/GbtTemplates/UI/GbtForm.cs` & `README.md`：标注页新增 `_chkSuppressTrailingZeros` 复选框（无坐标重叠）并更新说明与文档，准确描述 `DIMZIN=8/0`、`GBTBUILD` 非覆写与 `GBTRESTYLE` 语义。
  - `tests/GbtTemplates.Tests/DimStyleSemanticsTests.cs` & `JsonTests.cs`：双 TFM 覆盖 `ResolveDimZin`、默认值/克隆/归一化/预设重载、双 TFM JSON/StateStore 正负对照（含非布尔损坏拒止）、批处理消息格式及源码防回归守卫。

## 3. 送审前自检与宿主机确定性验证证据

- **Round 1 完整验证日志路径（未跟踪）**：`.agent/evidence/S4-r1.log`（含精确 `tree_ref`、双 TFM 产物字节数与 SHA-256、AutoCAD 2024/2026 实机命令测试全项结果）

### 3.1 机器命令验证证据（Round 1）

| 检查项 | 实测命令 | 退出码 | 关键输出摘要 | 结果 |
| --- | --- | :---: | --- | :---: |
| 双目标构建与产物零宿主 DLL 校验 | `powershell -File .\scripts\build-all.ps1` | `0` | `net48`（114,688 B, sha256 `5290756f...`）+ `net8.0-windows`（109,056 B, sha256 `5bbbc8d5...`），均 `0 警告 0 错误`，零 Autodesk DLL | `PASS` |
| 双目标 xUnit 单测（正负对照） | `dotnet test tests\GbtTemplates.Tests\GbtTemplates.Tests.csproj -c Release` | `0` | `net8.0-windows`: 1,352/1,352 PASS（0 警告）；`net48`: 1,352/1,352 PASS（0 警告） | `PASS` |
| AutoCAD 2024 (`net48`) 真机 `GBTSELFTEST` + S4 实机命令验收 | `accoreconsole.exe /s ...` | `0` | `SELFTEST` 348 行 `RESULT=PASS failures=0`；`ZERO_DIM_CREATED=NO`、`DIMZIN_FALSE_VAL=0`、`DIMZIN_TRUE_VAL=8`、`GBTBUILD_PRESERVED_DIMTXT=9.9`（150 样式）、`LOCKED_DIM_UNCHANGED=YES`、`RESTYLE_PRESERVED_DIMTXT=9.9`、`CURSTYLE_KEPT=YES` | `PASS` |
| AutoCAD 2026 (`net8`) 真机 `GBTSELFTEST` + S4 实机命令验收 | `accoreconsole.exe /s ...` | `0` | `SELFTEST` 348 行 `RESULT=PASS failures=0`；`ZERO_DIM_CREATED=NO`、`DIMZIN_FALSE_VAL=0`、`DIMZIN_TRUE_VAL=8`、`GBTBUILD_PRESERVED_DIMTXT=9.9`（150 样式）、`LOCKED_DIM_UNCHANGED=YES`、`RESTYLE_PRESERVED_DIMTXT=9.9`、`CURSTYLE_KEPT=YES` | `PASS` |
| Diff 格式洁净检查 | `git diff --check` | `0` | clean | `PASS` |

### 3.2 送审前人工/契约自核清单

- [x] `record.Dimtih = true; record.Dimtoh = true;` 默认值未改动（高风险人工闸门零触碰），仅修复误导注释（GB-16）
- [x] `GB-09` / `GB-10` / `GB-11` / `GB-12` 均已通过双 TFM 公开路径单测 + AutoCAD 2024/2026 真机实测验证
- [x] 生产代码净增约 ~150 行（远低于 600 行上限），全部修改/新增文件 UTF-8 无 BOM + LF
- [x] 未触碰 S1–S3 冻结契约及 S5–S6 范围

## 4. Review History

- **Round 1（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A98cf9df0-fdaa-4e01-8f00-afe805e34139%3Adelegate-task%3A9bb44bdd-df0d-458e-b2b1-98899d9b0d2c` | `tree_ref=c70551524987a43b445e8cecf0e7d76023330152` | `verdict=APPROVED`（`p0=0, p1=0, p2=1, scope_lock_applied=false, open_blockers=[]`）

## 5. Review Findings

| ID | 级别 | 位置（文件:行号） | 审查发现与反例 | 复审通过条件 | 状态 |
| --- | :---: | --- | --- | --- | :---: |
| S4-R1-01 | P2 | `DimStyleSemanticsTests.cs:345-354`, `S4-r1.log:19-27` | GB-10 预选集（`UsePickSet` + `SelectImplied()`）代码实现正确，但实机日志未单独记录预选集调用证据 | 非阻塞备忘，已纳入 S6 升级自检/多版本真机验证覆盖（补充真实预选集换样式对照） | Deferred to S6 |

## 6. Fix Map

| Finding ID | 修改文件与符号 | 修复要点（含结构不变量） | 新增/更新回归测试（公开路径） |
| --- | --- | --- | --- |
| - | 首轮直接 `APPROVED`（无 P0/P1） | `S4-R1-01`（P2）已记入 `.agent/handoff-S5.md` 纳入 S6 实机深化覆盖 | 双 TFM 1,352/1,352 PASS + AutoCAD 2024/2026 真机全项 PASS |

## 7. Active Blockers

| ID | 级别 | 描述 | 解除条件 |
| --- | :---: | --- | --- |
| `BLK-S4-GATE` | Gate | 已获独立跨模型审查 `APPROVED`（R1） | CLOSED |
