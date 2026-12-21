# S5 设计契约与独立审查包（Symbol Geometry Fixes & Preview Accuracy）

## 1. 阶段状态与边界声明

- **当前阶段**：`S5`（Symbol Geometry Fixes & Preview Accuracy）
- **状态机当前值**：`promotion_allowed`（`independent_review_approved = true`）
- **状态真相文件**：`meta/gate_status.json`
- **审查引擎配置源**：`.agent/reviewer-profile.md`
- **阶段 Diff 基线（`base_ref`）**：`72ad4c26a552e12dca86fd8b894d50968a0d5334`
- **本轮树快照（`tree_ref`）**：以本轮证据日志 `.agent/evidence/S5-r2.log` 及委派简报为准（上轮快照 `5647d397a58843652471e141d86bd6da5f09d8db`）
- **本阶段高风险闸门（`high_risk_gates`）**：`[]`（已核验 `record.Dimtih = true; record.Dimtoh = true;` 与原始 v1.2 发布目录/压缩包零触碰）
- **本阶段范围内（In Scope）**：
  - `GB-14`：修复 `valve`（改为左右闭合并严格关于 `x=0` 镜像对称的标准领结阀门几何，消除残缺边与 `(0,4)-(0,-4)` 重叠）、`sprinkler`（移除重叠线段 `(0,9)->(0,5)`）、`pile`（将编号 `"1"` 移至圆外与十字丝外 `(5.2, 2.5)` 避免被十字丝覆盖）；将上述 3 个已修复符号的块名版本后缀升级至 `_v2`（`GBT_SYM_VALVE_v2` / `GBT_SYM_SPRINKLER_v2` / `GBT_SYM_PILE_v2`），其余 31 个未改符号维持 `_v1`，确保既有 DWG 中的历史 `_v1` 块绝不被静默覆写或误复用。抽取纯逻辑单一真相源 `GbtSymbolGeometry.cs` 供 `GbtDrawing.cs` 与双 TFM 单测共用。
  - `GB-20`：抽取纯逻辑 `GbtPreviewLayout.cs`（直接调用 `GbtValidation.TryValidateFrameLayout` 作为唯一合法性真相源）并接入 `UI/GbtForm.cs` 的 `GbtPreview`：明确区分 `ShowOuterBorder`（开启实线外边界 / 关闭淡灰虚线纸张边界引导并在标题标注 `无外边界`）；标题栏按真实 180×56 mm 比例渲染且绝不再用 `Math.Min` 缩小掩盖溢出，当内框过小/塌陷/标题栏溢出或边距比例无效时显式展示红色溢出边界与底部告警条；工程通用版式绘制准确 6 行（5 条内横线 + 3 条列线），GB 四区版式对齐 `BuildGbTitleBlock`。
- **明确不做（Out of Scope，禁止审查员以此阻塞）**：
  - `GB-15`、`S2-R1-03`、`S4-R1-01`（归 S6：`GbtSelfTest.cs` 深度升级、四版本 AutoCAD 2018/2024/2025/2026 真机全覆盖与 `README.md` 终版更新）、34 个内置符号全部动态块/参数化改造、BricsCAD 27 宿主机二进制实测。

## 2. 设计与实现摘要（Design & Contract）

- **核心模块与文件**：
  - `src/GbtTemplates/GbtSymbolGeometry.cs`（新增）：无 CAD/WinForms 依赖的 34 符号几何与版本命名单一真相源。`NormalizeKey` 经 `GbtCatalog.GetSymbol(key).Key` 规范化（null/空/未知统一回退 `index` -> `GBT_SYM_INDEX_v1`）；`GetBlockVersion` 对 `valve`/`sprinkler`/`pile` 返回 `2`，其余 31 符号返回 `1`；`valve` 为 10 条线段零重叠镜像对称双闭合三角形领结，`sprinkler` 为 1 圆 4 线移除 `(0,9)->(0,5)`，`pile` 保持完整中心十字丝并将 `"1"` 置于 `(5.2, 2.5)`（距圆心 `≈5.77 > 4.2` 且不跨越 `x=0`/`y=0`）。
  - `src/GbtTemplates/Draw/GbtDrawing.cs`（修改）：`SymbolBlockName` 与 `EnsureSymbolBlock` 直接委托 `GbtSymbolGeometry`，移除约 260 行内联重复代码；`#if AUTOCAD ... #else ...` 与 `Dimtih`/`Dimtoh` 原样保持。
  - `src/GbtTemplates/GbtPreviewLayout.cs`（新增）：无 CAD/WinForms 依赖的预览布局引擎。直接调用 `GbtValidation.TryValidateFrameLayout` 决定 `IsValid` 与错误语义，并提供 `BuildForFormInput(settings, scaleText, w, h)` 供真实表单输入路径共享调用（不污染调用方已确认的 `settings.Scale`，解析失败时稳定返回 `IsValid=false` 与明确比例错误文案）；`TitleBlockRect` 始终按真实 `180×56 mm * PixelsPerMm` 锚定内框右下角，绝不用 `Math.Min` 缩小掩盖溢出；工程通用版式输出 `GenericRowCount = 6`（5 条等分横线 + `24/90/114` 三条竖线），GB 四区示意版式对齐主分区线（`62/180`）、左侧 7 条横线（8 行）、右侧 `y=8,18,32,46` 四条横线及 180×56 占用尺寸；对越界/NaN 边距及极小/零控件尺寸保持有限值不抛异常。
  - `src/GbtTemplates/UI/GbtForm.cs`（修改）：`GbtPreview` 改为经 `SetSettings(GbtSettings, string scaleText = null)` 接收克隆快照与当前原始比例文本并在 `OnPaint` 调用 `GbtPreviewLayout.BuildForFormInput`；`_cboScale.TextChanged` 与 `OnScaleChanged()` 失败路径均刷新 `RefreshDerived()`，使无效比例在修改边距期间持续触发预览告警并在恢复有效比例后消失，同时 `_settings.Scale` 不被污染；按 `ShowOuterBorder` 区分实线外边界与点线纸边引导；标题栏仅裁切至控件绘制区而不裁切至内框以直观暴露溢出并渲染红色警示态与底部告警条。
  - `tests/GbtTemplates.Tests/GbtTemplates.Tests.csproj`、`SymbolGeometryTests.cs`、`PreviewLayoutTests.cs`：编译链接 `GbtSymbolGeometry.cs` 与 `GbtPreviewLayout.cs`，覆盖全部 34 符号零重叠/有限坐标检查、`valve`/`sprinkler`/`pile` 精确几何与 `_v2`/`_v1` 版本校验、`GbtPreviewLayout.Build` 与 `TryValidateFrameLayout` 完整正负对照矩阵一致性、真实未缩放溢出、6 行/GB4 网格与极端尺寸防崩溃测试。

## 3. 送审前自检与宿主机确定性验证证据

- **Round 1 完整验证日志路径（未跟踪）**：`.agent/evidence/S5-r1.log`
- **Round 2 完整验证日志路径（未跟踪）**：`.agent/evidence/S5-r2.log`

### 3.1 机器命令验证证据（Round 2 最新全量验证）

| 检查项 | 实测命令 | 退出码 | 关键输出摘要 | 结果 |
| --- | --- | :---: | --- | :---: |
| 双目标构建与产物零宿主 DLL 校验 | `powershell -File .\scripts\build-all.ps1` | `0` | `net48`（123,904 B, sha256 `f85ac545...`）+ `net8.0-windows`（118,272 B, sha256 `f531db4c...`），均 `0 警告 0 错误`，零 Autodesk DLL | `PASS` |
| 双目标 xUnit 单测（含 R2 回归正负对照） | `dotnet test tests\GbtTemplates.Tests\GbtTemplates.Tests.csproj -c Release` | `0` | `net8.0-windows`: 1,724/1,724 PASS（0 警告）；`net48`: 1,724/1,724 PASS（0 警告） | `PASS` |
| AutoCAD 2024 (`net48`) 真机 `GBTSELFTEST`（R2 重建产物） | `accoreconsole.exe /s ...` | `0` | `GBTSELFTEST` 348 行 `symbols=34/34` `RESULT=PASS failures=0`（历史 `_v1` 保护与 `_v2` 块实体回读已在 R1 同分支实测通过，R2 未改 CAD 绘制代码） | `PASS` |
| AutoCAD 2026 (`net8`) 真机 `GBTSELFTEST`（R2 重建产物） | `accoreconsole.exe /s ...` | `0` | `GBTSELFTEST` 348 行 `symbols=34/34` `RESULT=PASS failures=0` | `PASS` |
| Diff 格式洁净检查 | `git diff --check` | `0` | clean | `PASS` |

### 3.2 送审前人工/契约自核清单

- [x] `GB-14`：`valve`/`sprinkler`/`pile` 几何缺陷全部修复且升级 `_v2`，其余 31 符号维持 `_v1`，AutoCAD 2024/2026 真机实测历史 `_v1` 块不被覆写或复用
- [x] `GB-20`：`GbtPreviewLayout.Build` 与 `GbtValidation.TryValidateFrameLayout` 单一真相源 100% 对齐，绝不以 `Math.Min` 缩小标题栏掩盖溢出，工程通用 6 行、GB 四区对齐、外边界开关区分明确
- [x] `src/` 净增行数 `+342`（新增 667 行，其中约 260 行为自 `GbtDrawing.cs` 移至 `GbtSymbolGeometry.cs` 的重构搬迁，删减 325 行），所有文件 UTF-8 无 BOM + LF
- [x] `record.Dimtih = true; record.Dimtoh = true;` 与 S1–S4 冻结契约零变动，未触碰原始 v1.2 发布目录/`.zip`

## 4. Review History

- **Round 1（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A40858447-2483-4b77-b701-98385173ca27%3Adelegate-task%3A3656eb06-43d1-409c-8e19-fff5f81521a6` | `tree_ref=5647d397a58843652471e141d86bd6da5f09d8db` | `verdict=review_failed`（`p0=0, p1=1, p2=1, scope_lock_applied=false, open_blockers=["S5-R1-01"]`）
- **Round 2（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A40858447-2483-4b77-b701-98385173ca27%3Adelegate-task%3A7a202a25-a9de-43ce-84bc-098f5676878b` | `tree_ref=968b6ab5e6feff4119a1c1a5f6631d79a4da6343` | `verdict=APPROVED`（`p0=0, p1=0, p2=0, scope_lock_applied=true, open_blockers=[]`）

## 5. Review Findings

| ID | 级别 | 位置（文件:行号） | 审查发现与反例 | 复审通过条件 | 状态 |
| --- | :---: | --- | --- | --- | :---: |
| S5-R1-01 | P1 | `src/GbtTemplates/UI/GbtForm.cs:516,605,636,837` | 从有效 `1:100` 输入无效比例 `1:0` 后，`OnScaleChanged()` 失败直接返回未刷新预览，且 `CaptureControls()` 保留旧有效比例，导致关闭弹窗或随后修改边距时预览仍显示正常状态而非无效比例告警 | 真实表单输入路径将比例解析失败状态传入预览且不污染已确认 `_settings.Scale`；验证 `1:100 -> 1:0 -> 修改边距 -> 1:50` 期间告警持续并在恢复有效比例后消失；补充经实际共享输入路径的正负回归测试 | CLOSED (R2) |
| S5-R1-02 | P2 | `src/GbtTemplates/GbtPreviewLayout.cs:162-174` | GB 四区预览为简化示意图（主分区线 + 左侧 7 条横线 + 右侧 4 条横线），未绘其余 9 条内部竖线；不影响占用尺寸、溢出判定及 CAD 实际出图 | 非阻塞备忘（P2）；明确设计摘要所述对齐范围为主分区、行线与 180×56 占用尺寸 | Memo (P2) |

## 6. Fix Map

| Finding ID | 修改文件与符号 | 修复要点（含结构不变量） | 新增/更新回归测试（公开路径） |
| --- | --- | --- | --- |
| S5-R1-01 | `src/GbtTemplates/GbtPreviewLayout.cs` (`BuildForFormInput`)、`src/GbtTemplates/UI/GbtForm.cs` (`GbtForm` / `GbtPreview`)、`tests/GbtTemplates.Tests/PreviewLayoutTests.cs` | 统一共享入口 `GbtPreviewLayout.BuildForFormInput(settings, scaleText, w, h)`：绝不污染调用方已确认的 `settings.Scale`；通过 `GbtCatalog.TryParseScale(scaleText, ...)` 解析当前文本，失败时以非法比例路径走 `TryValidateFrameLayout` 生成无效态与明确比例错误文案。`GbtForm` 在 `OnScaleChanged` 失败路径与 `_cboScale.TextChanged` 均刷新 `RefreshDerived()` 并向 `GbtPreview.SetSettings(_settings, _cboScale.Text ?? "")` 传入当前原始比例文本 | 在 `PreviewLayoutTests.cs` 新增经 `BuildForFormInput` 的正负对照与 `1:100 -> 1:0 -> 修改边距 -> 1:50` 端到端状态序列测试（含非法比例 + 有效/无效边距、空串、非数字文本、已确认 `settings.Scale` 不被污染断言） |

## 7. Active Blockers

| ID | 级别 | 描述 | 解除条件 |
| --- | :---: | --- | --- |
| `BLK-S5-GATE` | Gate | 已获独立跨模型审查 `APPROVED`（R2 范围锁定复审闭合 `S5-R1-01`） | CLOSED |
