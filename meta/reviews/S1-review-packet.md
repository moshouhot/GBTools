# S1 设计契约与独立审查包（AutoCAD 2015-2026 Multi-Target Build & Config/Scale/Frame Validation）

## 1. 阶段状态与边界声明

- **当前阶段**：`S1`（AutoCAD 2015-2026 Multi-Target Build & Config/Scale/Frame Validation）
- **状态机当前值**：`promotion_allowed`（`independent_review_approved = true`）
- **状态真相文件**：`meta/gate_status.json`
- **审查引擎配置源**：`.agent/reviewer-profile.md`
- **阶段 Diff 基线（`base_ref`）**：`63ed9cd0c2f541cad82210402fb3a594be6a1c5f`
- **本轮树快照（`tree_ref`）**：以本轮证据日志 `.agent/evidence/S1-r2.log` 及委派简报记录为准（因 `meta/reviews/` 受 Git 跟踪，避免循环修改导致 `tree_ref` 偏移）
- **上轮树快照（`prev_round_ref`）**：`ae3248e9990ac4078b6f8d3c65345f78acea18ef`
- **本阶段高风险闸门（`high_risk_gates`）**：`[]`
- **本阶段范围内（In Scope）**：
  - 扩展 `src/GbtTemplates/GbtTemplates.csproj` 支持 AutoCAD 2015–2024（`net48` + `AutoCAD.NET.Core 20.0.1`，`ExcludeAssets="runtime"`，零第三方运行期 DLL 依赖）与 AutoCAD 2025–2026（`net8.0-windows` + `AutoCAD.NET.Core 25.0.0`），保留 `-p:CadTarget=BricsCAD` 条件编译；新增 `GBTools.sln`、更新 `scripts/build-all.ps1` 与 `tests/GbtTemplates.Tests` 双目标（`net48;net8.0-windows`）纯逻辑单元测试。
  - 修复 `GB-05`：抽象共享纸面毫米图框校验函数 `GbtValidation.TryValidateFrameLayout`，统一覆盖 `InsertFrame`、`ApplyAll`、`GBTQ` 与 `GbtDrawing.CreateFrame`。
  - 修复 `GB-06`：统一 `GbtSettings.Normalize()` 与 WinForms `NumericUpDown` 数值范围常量（含 `NaN`/`Infinity`/超界处理），安全处理 `profiles.json` 中的 `null` 条目。
  - 修复 `GB-07`：严格十进制比例解析与 `AwayFromZero` 三位小数舍入，保证往返一致。
- **明确不做（Out of Scope，禁止审查员以此阻塞）**：
  - `GB-01..04`（归 S2）、`GB-08/13`（归 S3）、`GB-09..12/16`（归 S4）、`GB-14/20`（归 S5）、`GB-15`（归 S6）、BricsCAD 27 本机二进制运行。

## 2. 设计与实现摘要（Design & Contract）

- **核心模块与文件**：
  - `src/GbtTemplates/GbtTemplates.csproj` / `GBTools.sln` / `scripts/build-all.ps1`：AutoCAD 双目标（`net48;net8.0-windows`）+ `AutoCAD.NET.Core 20.0.1 / 25.0.0`（`ExcludeAssets="runtime" PrivateAssets="all"`），`net48` 零第三方运行期依赖；保留 `CadTarget=BricsCAD` 条件编译。
  - `src/GbtTemplates/GbtValidation.cs`：单一数值范围常量源（含 `ScaleMinDecimal = 0.001m`、`ScaleMaxDecimal = 100000m`）、十进制 `RoundScale(decimal)` / `RoundScale(double)` 与 1:1 纸面毫米图框校验 `TryValidateFrameLayout`。
  - `src/GbtTemplates/GbtJson.cs`：`net8.0-windows` 用 `System.Text.Json`，`net48` 用内置 `JavaScriptSerializer` + 有序字典确定性序列化，读取 `profiles.json` 自动过滤 `null` 条目。
  - `src/GbtTemplates/GbtCatalog.cs`：严格 `TryParseScale` 直接按 `decimal.TryParse` 校验范围并做十进制 3 位 `AwayFromZero` 舍入（超大数字溢出返回范围错误不抛异常）。
  - `src/GbtTemplates/GbtSettings.cs` / `GbtCommands.cs` / `Draw/GbtDrawing.cs` / `UI/GbtForm.cs`：统一数值范围与纸面 mm 校验。

## 3. 送审前自检与宿主机确定性验证证据

- **Round 2 完整验证日志路径（未跟踪）**：`.agent/evidence/S1-r2.log`（含精确 `tree_ref`、双 TFM 产物字节数与 SHA-256 哈希）

### 3.1 机器命令验证证据（Round 2）

| 检查项 | 实测命令 | 退出码 | 关键输出摘要 | 结果 |
| --- | --- | :---: | --- | :---: |
| 双目标构建与产物零宿主 DLL 校验 | `powershell -File .\scripts\build-all.ps1` | `0` | `net48`（88,576 B, sha256 `7ddfc4e5...`）+ `net8.0-windows`（87,040 B, sha256 `a42d425a...`），均 `0 警告 0 错误`，零 Autodesk DLL | `PASS` |
| 双目标 xUnit 单测（正负对照） | `dotnet test tests\GbtTemplates.Tests\GbtTemplates.Tests.csproj -c Release` | `0` | `net8.0-windows`: 211/211 PASS；`net48`: 211/211 PASS（含 14 条十进制中点/邻值/布局流转新回归） | `PASS` |
| AutoCAD 2024 (`net48`) 真机自检 | `accoreconsole.exe /s ...` (`NETLOAD` + `GBTSELFTEST`) | `0` | `ReportLines=348, RESULT=PASS failures=0`（使用 `7ddfc4e5...` 产物） | `PASS` |
| AutoCAD 2026 (`net8`) 真机自检 | `accoreconsole.exe /s ...` (`NETLOAD` + `GBTSELFTEST`) | `0` | `ReportLines=348, RESULT=PASS failures=0`（使用 `a42d425a...` 产物） | `PASS` |
| Diff 格式洁净检查 | `git diff --check` | `0` | clean | `PASS` |

### 3.2 送审前人工/契约自核清单

- [x] `S1-R1-01`（十进制比例中点舍入）已通过公开入口 `TryParseScale`、`ParseScale`、`FormatScale`、`Normalize`、`TryValidateFrameLayout` 在 `net48` 与 `net8.0-windows` 双 TFM 回归验证
- [x] `S1-R1-02`（P2 证据可追溯性）已闭环：R2 日志记录精确 `tree_ref` 及实际验证 DLL 字节数与 SHA-256 哈希
- [x] 生产代码净增符合 `≤ 600` LOC 上限

## 4. Review History

- **Round 1（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A758137af-8363-4f35-b419-cb9117d7e2ad%3Adelegate-task%3A0ed18879-e9b2-43ce-856f-063fb0ff0cf1` | `tree_ref=ae3248e9990ac4078b6f8d3c65345f78acea18ef` | `verdict=review_failed`（`p0=0, p1=1, p2=1, open_blockers=["S1-R1-01"]`）
- **Round 2（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A758137af-8363-4f35-b419-cb9117d7e2ad%3Adelegate-task%3Aaff5bf07-a380-43bc-ac4c-444042dbe822` | `tree_ref=22b11179de20c481f27fbb0c97fb4013be036163` | `verdict=APPROVED`（`p0=0, p1=0, p2=0, scope_lock_applied=true, open_blockers=[]`）

## 5. Review Findings

| ID | 级别 | 位置（文件:行号） | 审查发现与反例 | 复审通过条件 | 状态 |
| --- | :---: | --- | --- | --- | :---: |
| S1-R1-01 | P1 | `src/GbtTemplates/GbtCatalog.cs:335,346`; `src/GbtTemplates/GbtValidation.cs:54` | `TryParseScale` 先转 `double` 再执行 3 位 `AwayFromZero` 舍入，二进制误差导致 `1:1.0005` 得 `1:1`（应为 `1:1.001`）、`1:1.2345` 得 `1:1.234`（应为 `1:1.235`） | 比例文本解析按十进制精确范围判断与 `AwayFromZero` 三位小数舍入，与 `Normalize`/`FormatScale`/再次解析一致，双 TFM 公开入口补齐中点及相邻值回归测试 | CLOSED |
| S1-R1-02 | P2 | `meta/reviews/S1-review-packet.md:10`; `.agent/evidence/S1-r1.log:11` | R1 审查包 `tree_ref` 与委派快照不一致且日志 DLL 字节数未随最终构建更新 | R2 统一 `tree_ref` 并记录实测验证 DLL 字节数与 SHA-256（非阻塞备忘） | Addressed |

## 6. Fix Map

| Finding ID | 修改文件与符号 | 修复要点（含结构不变量） | 新增/更新回归测试（公开路径） |
| --- | --- | --- | --- |
| S1-R1-01 | `src/GbtTemplates/GbtValidation.cs` (`ScaleMinDecimal`, `ScaleMaxDecimal`, `RoundScale(decimal)`, `RoundScale(double)`); `src/GbtTemplates/GbtCatalog.cs` (`TryParseScale`) | 文本比例解析直接经 `decimal.TryParse` 校验 `[0.001m, 100000m]` 并执行 `Math.Round(decValue, 3, AwayFromZero)`，溢出按范围错误优雅拒止不抛异常；`RoundScale(double)` 经 `(decimal)value` 舍入确保 `Normalize`、`FormatScale` 与 `TryParseScale` 语义完全一致 | `tests/GbtTemplates.Tests/ScaleParseTests.cs` (`Midpoints_RoundAwayFromZero`, `OutOfRangeNeighbours_AreRejected`); `tests/GbtTemplates.Tests/NormalizeTests.cs` (`ScaleMidpoint_IsConsistentAcrossEntrypoints`, `ScaleMidpoint_FlowsIntoFrameLayout`)，双 TFM 211/211 PASS |

## 7. Active Blockers

| ID | 级别 | 描述 | 解除条件 |
| --- | :---: | --- | --- |
| `BLK-S1-GATE` | Gate | 已获独立跨模型审查 `APPROVED`（R2） | CLOSED |
