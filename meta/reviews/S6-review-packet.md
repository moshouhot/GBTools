# S6 设计契约与独立审查包（Cross-Version SelfTest Upgrade, Multi-Host Verification & Docs）

## 1. 阶段状态与边界声明

- **当前阶段**：`S6`（Cross-Version SelfTest Upgrade, Multi-Host Verification & Docs）
- **状态机当前值**：`promotion_allowed`（`independent_review_approved = true`）
- **状态真相文件**：`meta/gate_status.json`
- **审查引擎配置源**：`.agent/reviewer-profile.md`
- **阶段 Diff 基线（`base_ref`）**：`e11241e1b319d1ce22d3fa1d2c890f1e6730ff59`
- **本轮树快照（`tree_ref`）**：以本轮证据日志 `.agent/evidence/S6-r2.log` 及委派简报为准（上轮快照 `112a741d71efcd37e0622e6ce5987dbd03734405`）
- **本阶段高风险闸门（`high_risk_gates`）**：`[]`（已核验 `record.Dimtih = true; record.Dimtoh = true;` 与原始 v1.2 发布包/`.zip` 零触碰，未执行 `git push`）
- **本阶段范围内（In Scope）**：
  - `GB-15`：全面升级 `GbtSelfTest.cs` 并新增无 CAD 依赖的 `GbtSelfTestReport.cs`，所有检查项改为**提交后新事务回读真实数据库状态**，覆盖：150 套标注样式与 `DIMZIN` 8/0 往返、`GBTBUILD` 非覆写、150 种图框组合 + 机械 A3 真实提交边框/块/属性回读 + 跨行业非零原点非 1:1 比例 GB 四区（建筑 `1:2.5`、测绘 `1:50`）回读与属性包围盒校验、34 符号 + 历史 `_v1` 保护与 `valve`/`sprinkler`/`pile` `_v2` 几何回读、`GBTRESTYLE`/`GBTRESTYLEALL` 0 标注零写入 + 锁定图层跳过 + 已有样式保留；报告头部输出新鲜度指纹（`run_id`、`host`、`host_version`、`target_framework`、`assembly`、`candidate` SHA-256/bytes/mtime）；写入报告失败时**明确抛错并报告失败**（绝不静默吞错）。
  - 闭合历史 P2 备忘 **`S2-R1-03`**（自检中实测同名不兼容 `_v3` 块不被修改且退避新建 `_v3_1`）与 **`S4-R1-01`**（自检中通过 `SetImpliedSelection` + 共享 `RunRestyleSelection` 与 `CommandFlags.UsePickSet` 反射校验实测先选后命令换样式）。
  - 完成 **AutoCAD 2018 / 2024（`net48`）与 AutoCAD 2025 / 2026（`net8.0-windows`）** 四版本真机 `accoreconsole.exe` 全覆盖验证及不可写报告路径实机负对照。
  - 更新根 `README.md`：准确说明 AutoCAD 2015–2026 双目标构建/加载、S1–S6 完整命令与状态语义、升级后 `GBTSELFTEST` 契约，并如实披露 **BricsCAD 27** 保持 `#if AUTOCAD ... #else ...` 共享源码条件编译兼容但本机未安装 SDK 未做二进制实测。
- **明确不做（Out of Scope，禁止审查员以此阻塞）**：
  - BricsCAD 27 宿主机二进制编译/运行实测（本机无 BricsCAD SDK，已在 `README.md` 如实披露）、AutoCAD 2013/2014 或 2027（.NET 10）兼容承诺、单机毫秒耗时硬门槛、推送远端 Git 或修改原始 v1.2 发布归档。

## 2. 设计与实现摘要（Design & Contract）

- **核心模块与文件**：
  - `src/GbtTemplates/GbtSelfTestReport.cs`（新增，135 行）：纯逻辑无 CAD 依赖模块，提供 `GbtSelfTestMetadata`（唯一 32 位 `RunId`、时间戳、`Host`/`HostVersion`/`TargetFramework`/`AssemblyPath`/`Candidate`）、兼容 `net48` 与 `net8.0-windows` 的 `SHA256.Create()` 候选 DLL 指纹计算 `ComputeCandidateFingerprint`、`FormatHeaderLines` 及 fail-loudly 报告写入函数 `WriteReport`（UTF-8 无 BOM，自动建父目录，IO/权限异常带路径包装并保留 `InnerException` 向上抛出，绝不吞错）。
  - `src/GbtTemplates/GbtCommands.cs`（修改）：抽取 `internal static RunRestyleSelection` 与 `RunRestyleAll` 供 `GBTRESTYLE` / `GBTRESTYLEALL` 与 `GbtSelfTest` 共享同一公开/内部执行路径（避免自检污染用户 `%AppData%\GBTools\settings.json`）；升级 `GbtSelfTestCommand`（添加 `CommandFlags.UsePickSet` 使自检内部 `SetImpliedSelection` 在命令执行期间对 `SelectImplied` 可见；捕获写入异常时显式输出 `"自检失败: ..."` 而绝不伪报成功；按 `RESULT=PASS` 区分 `"自检通过"` 与 `"自检发现失败项"`）。
  - `src/GbtTemplates/GbtSelfTest.cs`（重写）：5 大分段（单段异常不遮蔽后续检查），全部采用提交后新事务回读：
    1. 150 套标注样式全部变量 + `DIMZIN` 8↔0 往返 + `DIMTIH`/`DIMTOH` 为 `true`；
    2. `GBTBUILD` 保留自定义 `Dimtxt=9.9`（`created=0, skippedExisting=150`）、不改 `db.Dimstyle` 并恢复预设；
    3. 150 种图框组合 + 机械 A3 真实 `GbtActions.Execute` 边框/块/12 属性回读 + 建筑 `1:2.5`（含 `F04="赵总工"`、`F09="1:2.5"`）与测绘 `1:50`（`F09="1:50"`）非零原点 GB 四区块位置/缩放/10 属性及属性 WCS 坐标落点校验 + `化工` 不兼容 `_v3` 块保留与 `_v3_1` 退避校验（`S2-R1-03`）；
    4. 34 符号 + 预置 `_v1` 哨兵圆未改 + `VALVE_v2`/`SPRINKLER_v2`/`PILE_v2` 真实实体回读；
    5. 空白图前置校验 + 0 标注 `RunRestyleAll` 零变更 + `GBTRESTYLE` `UsePickSet` 反射校验 + `SetImpliedSelection` 预选集换样式（含锁定图层跳过、非标注忽略、已有样式 `Dimtxt=7.7` 不覆盖、当前样式不变，`S4-R1-01`）+ `RunRestyleAll` 全图换样式回读；
    6. 调用 `GbtSelfTestReport.WriteReport` 落盘，失败则记录日志并向上抛错。
  - `tests/GbtTemplates.Tests/GbtTemplates.Tests.csproj` & `SelfTestReportTests.cs`（新增，163 行）：双 TFM 链接 `GbtSelfTestReport.cs`，覆盖新鲜度头部、`CurrentTargetFramework`、`ComputeCandidateFingerprint` 独立 SHA-256 与变更敏感性、空/缺失路径、`WriteReport` UTF-8 无 BOM 写入/覆写旧报告及 3 类不可写路径 fail-loudly 负对照。
  - `README.md`（更新）：完整对齐 AutoCAD 2015–2026 双目标产物、构建/加载、S1–S6 行为、`GBTSELFTEST` 与第 8 节“验证状态”如实披露。

## 3. 送审前自检与宿主机确定性验证证据

- **Round 1 完整验证日志路径（未跟踪）**：`.agent/evidence/S6-r1.log`
- **Round 2 完整验证日志路径（未跟踪）**：`.agent/evidence/S6-r2.log`

### 3.1 机器命令验证证据（Round 2 最新全量验证）

| 检查项 | 实测命令 | 退出码 | 关键输出摘要 | 结果 |
| --- | --- | :---: | --- | :---: |
| 双目标构建与产物零宿主 DLL 校验 | `powershell -File .\scripts\build-all.ps1` | `0` | `net48`（151,552 B, sha256 `b09ebe9b...`）+ `net8.0-windows`（145,920 B, sha256 `b1c09783...`），均 `0 警告 0 错误`，零 Autodesk DLL | `PASS` |
| 双目标 xUnit 单测（含 R2 预检与回读正负对照） | `dotnet test tests\GbtTemplates.Tests\GbtTemplates.Tests.csproj -c Release` | `0` | `net8.0-windows`: 1,755/1,755 PASS（0 警告）；`net48`: 1,755/1,755 PASS（0 警告） | `PASS` |
| AutoCAD 2018 (`net48`, `22.0s`) 真机 `GBTSELFTEST` | `accoreconsole.exe /s ...` | `0` | 53 行，`run_id=a71efc91...`，含 `clean-drawing-guard`、`targetCreated=False dimstyles=3->3`、`150/150` 提交回读+缺线负对照、`34/34` 符号引用回读、`RESULT=PASS failures=0` | `PASS` |
| AutoCAD 2024 (`net48`, `24.3`) 真机 `GBTSELFTEST` | `accoreconsole.exe /s ...` | `0` | 53 行，`run_id=5ebf5137...`，`RESULT=PASS failures=0` | `PASS` |
| AutoCAD 2025 (`net8`, `25.0`) 真机 `GBTSELFTEST` | `accoreconsole.exe /s ...` | `0` | 53 行，`run_id=c158865b...`，`RESULT=PASS failures=0` | `PASS` |
| AutoCAD 2026 (`net8`, `25.1`) 真机 `GBTSELFTEST` + `acadiso.dwt` | `accoreconsole.exe /s ...` & `/i acadiso.dwt` | `0` | 53 行，`run_id=7ab69de6...`，默认空白图与真实 `acadiso.dwt` 均 `clean-drawing-guard PASS`、`RESULT=PASS failures=0` | `PASS` |
| AutoCAD 2024 & 2026 公开 `GBTSELFTEST` 非空白/自定义样式保护实机负对照（`S6-R1-02`） | 预置自定义 `GBT-Custom-A4` (`Dimtxt=6.6`) 零标注图 & 预置 1 条标注图执行 `GBTSELFTEST` | `0` | 双版本均零写入拒止：`DIMTXT=6.6 / ENTITIES=0` 与 `ENTITIES=1 / GBT_MECH_A3=NO`，报告输出 `FAIL clean-drawing-guard refused without modifying drawing: ...` 与 `RESULT=FAIL failures=1` | `PASS` |
| Diff 格式洁净检查 | `git diff --check` | `0` | clean | `PASS` |

### 3.2 送审前人工/契约自核清单

- [x] `GB-15`：所有检查项均为提交后新事务回读；报告含 `run_id`、`host`、`host_version`、`target_framework`、`assembly`、`candidate` 新鲜度元数据；写入失败双 TFM 单测 + AutoCAD 2026 真机均验证 fail-loudly 绝不吞错
- [x] `S2-R1-03`（不兼容 `_v3` 块退避 `_v3_1`）与 `S4-R1-01`（`SetImpliedSelection` 预选集 `GBTRESTYLE` 实机验证）均已在 AutoCAD 2018/2024/2025/2026 四版本真机全绿通过
- [x] `README.md` 已完整对齐 S1–S6 现状并如实披露 BricsCAD 27 未做本机二进制实测、无单机耗时硬承诺
- [x] `src/` 净增行数 `+544`（`764 - 220`，低于 600 净增上限），全部文件 UTF-8 无 BOM + LF，高风险人工闸门零触碰

## 4. Review History

- **Round 1（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A40858447-2483-4b77-b701-98385173ca27%3Adelegate-task%3A165555bf-df1a-4e21-a3f5-9bcf5005771b` | `tree_ref=112a741d71efcd37e0622e6ce5987dbd03734405` | `verdict=review_failed`（`p0=0, p1=2, p2=2, scope_lock_applied=false, open_blockers=["S6-R1-01", "S6-R1-02"]`）
- **Round 2（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A40858447-2483-4b77-b701-98385173ca27%3Adelegate-task%3A7e4c15f8-f561-4cca-82c7-204249d014c4` | `tree_ref=f322d4c02cdc72b6ed34bbb50538f2af1a5b460e` | `verdict=APPROVED`（`p0=0, p1=0, p2=0, scope_lock_applied=true, open_blockers=[]`）

## 5. Review Findings

| ID | 级别 | 位置（文件:行号） | 审查发现与反例 | 复审通过条件 | 状态 |
| --- | :---: | --- | --- | --- | :---: |
| S6-R1-01 | P1 | `GbtSelfTest.cs:312-329`, `README.md:195-199` | 150 种图框组合仍在回滚事务（`tr.Abort()`）中仅检查 `GbtFrameInfo` 返回值，未做提交后新事务实际数据库回读 | 通过真实 `CreateFrame` 提交 150 组合（独立侧库隔离）并在新事务逐项回读实际边框线、块引用、尺寸与 12 属性；补充同路径缺失实体负对照并更新四版本实机报告 | CLOSED (R2) |
| S6-R1-02 | P1 | `GbtSelfTest.cs:78-82,245-256,515-546` | 空白图前置检查发生在实际写入之后且只检查标注数量，会静默覆盖企业 DWT 中已有自定义 `GBT-*` 样式或污染非空白用户图 | 在首次 DB 写入前执行只读前置护卫检查（检查已有实体/标注、`GBT-*` 样式、`GBT_*` 块、`GBT-*`/`GBT-SELFTEST-LOCKED` 图层），任一冲突即零写入立即拒绝；经公开 `GBTSELFTEST` 实测自定义同名样式零标注图与已有标注图均零改写 | CLOSED (R2) |
| S6-R1-03 | P2 | `GbtSelfTest.cs:455-475` | 34 符号汇总未核验 `InsertSymbol` 返回的块引用 `ObjectId` | 非阻塞备忘（P2），R2 一并核验 34 个提交后的 `BlockReference` | CLOSED (R2) |
| S6-R1-04 | P2 | `GbtSelfTest.cs:518-531` | 零标注检查在样式已创建后运行，未直接验证样式表零新增 | 非阻塞备忘（P2），R2 将零标注检查提前至 `CheckDimStyles` 之前并核验目标样式未创建且样式表数量不变 | CLOSED (R2) |

## 6. Fix Map

**结构不变量（≤5 行）**：
1. 任何 DB 写入前必先通过只读 `PreflightCleanDrawing`（共享 `GbtSelfTestReport.FindPreflightConflicts`），发现已有布局实体、`GBT-*` 样式、`GBT_*` 块或 `GBT-*`/`GBT-SELFTEST-LOCKED` 图层即**零写入立即拒止**并落盘失败报告。
2. 150 种图框组合全部在隔离侧库 `new Database(true, true)`（`try/finally` 维护 `WorkingDatabase`）上经真实 `GbtDrawing.CreateFrame` **提交**，并在新事务通过共享 `GbtSelfTestReport.EvaluateFrameReadback` 逐项回读 4 外框+4 内框+块引用+12 属性（零 `tr.Abort()`）。
3. 零标注 `RunRestyleAll` 置于 `CheckDimStyles` 之前以在未建样式的洁净表上直接证明零写入；34 符号逐一保存并回读 `InsertSymbol` 返回的 `BlockReference`。

| Finding ID | 修改文件与符号 | 修复要点（含结构不变量） | 新增/更新回归测试（公开路径） |
| --- | --- | --- | --- |
| S6-R1-01 | `src/GbtTemplates/GbtSelfTestReport.cs` (`EvaluateFrameReadback`)、`src/GbtTemplates/GbtSelfTest.cs` (`CheckFrameCombinationsCommitted`)、`README.md` | 取消 `tr.Abort()`，改在独立 `new Database(true, true)` 上按网格偏移提交全部 150 组合，在新事务逐项回读边框线、标题栏块引用、缩放与 12 属性并调用 `EvaluateFrameReadback`；同路径附加删线/缺块负对照 | `SelfTestReportTests.cs` 新增 `EvaluateFrameReadback` 正负对照；`GbtSelfTest.cs` 含隔离侧库实机负对照；四版本 AutoCAD 实机复跑 |
| S6-R1-02 | `src/GbtTemplates/GbtSelfTestReport.cs` (`FindPreflightConflicts`)、`src/GbtTemplates/GbtSelfTest.cs` (`Run`, `PreflightCleanDrawing`)、`README.md` | 在 `Run` 首次写入前运行只读 `PreflightCleanDrawing` 检查布局实体数、`GBT-*` 样式、`GBT_*` 块、`GBT-*`/`GBT-SELFTEST-LOCKED` 图层；任一冲突即零 DB 写入直接写 `RESULT=FAIL` 报告返回 | `SelfTestReportTests.cs` 新增 `FindPreflightConflicts` 正负对照；AutoCAD 2024/2026 真机执行公开 `GBTSELFTEST` 验证自定义 `GBT-机械-A4` (`Dimtxt=6.6`) 零标注图与已有标注图均零改写 |
| S6-R1-03 / S6-R1-04 | `src/GbtTemplates/GbtSelfTest.cs` (`CheckSymbols`, `CheckZeroDimRestyle`) | 保存并回读 34 个 `InsertSymbol` 返回的 `BlockReference`；将 0 标注 `RunRestyleAll` 提前至建样式前并核验 `GBT-通用-A3` 不存在且样式表总数不变 | 四版本 AutoCAD 真机 `GBTSELFTEST` 全项 PASS |

## 7. Active Blockers

| ID | 级别 | 描述 | 解除条件 |
| --- | :---: | --- | --- |
| `BLK-S6-GATE` | Gate | 已获独立跨模型审查 `APPROVED`（R2 范围锁定复审闭合 `S6-R1-01`、`S6-R1-02`、`S6-R1-03`、`S6-R1-04`） | CLOSED |
