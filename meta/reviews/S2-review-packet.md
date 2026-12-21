# S2 设计契约与独立审查包（Discipline Switching & Deterministic Title Block Field Model）

## 1. 阶段状态与边界声明

- **当前阶段**：`S2`（Discipline Switching & Deterministic Title Block Field Model）
- **状态机当前值**：`promotion_allowed`（`independent_review_approved = true`）
- **状态真相文件**：`meta/gate_status.json`
- **审查引擎配置源**：`.agent/reviewer-profile.md`
- **阶段 Diff 基线（`base_ref`）**：`efe9fd7c7efa34897c8af078a1bbc7fb8e5b5a24`
- **本轮树快照（`tree_ref`）**：以本轮证据日志 `.agent/evidence/S2-r2.log` 及委派简报为准
- **上轮树快照（`prev_round_ref`）**：`df0b5f546fdc8dc97bcc282283817071afc68932`
- **本阶段高风险闸门（`high_risk_gates`）**：`[]`
- **本阶段范围内（In Scope）**：
  - `GB-01` / `GB-02` / `GB-03` / `GB-04`：确定性 30 行业双版式映射、`_v3` 块名与不兼容退避、GB 四区比例派生与建筑 `F04` 审定显式支持、按行业隔离 `DisciplineFields` 与旧版 v1.2 配置载入脏字段净化。
- **明确不做（Out of Scope，禁止审查员以此阻塞）**：
  - `GB-08/13`（归 S3）、`GB-09..12/16`（归 S4）、`GB-14/20`（归 S5）、`GB-15`（归 S6）、BricsCAD 27 本机二进制运行。

## 2. 设计与实现摘要（Design & Contract）

- **核心模块与文件**：
  - `src/GbtTemplates/GbtTitleBlockModel.cs`：无 CAD 依赖的标题栏槽位与状态转移单一真相源，新增 `SanitizeLegacyFields(GbtSettings)`：对 `SettingsVersion < 2` 的旧版配置仅保留当前行业 12 项目录字段并清理跨行业残留键，升级 `SettingsVersion = 2`。
  - `src/GbtTemplates/GbtSettings.cs` & `src/GbtTemplates/GbtJson.cs`：新增 `CurrentSettingsVersion = 2` / `SettingsVersion` 与 `DisciplineFields`；在 `net48`（`MapSettings`）与 `net8.0-windows`（`JsonDocument`）反序列化入口均基于原始 JSON 显式检测 `SettingsVersion >= 2`（不依赖 C# 默认值），旧版 `settings.json` / `profiles.json` 自动触发 `SanitizeLegacyFields`，新版配置完整保留显式编辑值（含建筑 `审定`）。
  - `src/GbtTemplates/Draw/GbtDrawing.cs` & `UI/GbtForm.cs`：`_v3` 标题栏块定义、属性结构核验与 `_1` 退避、按版式动态网格展示及状态转移委托。
  - `tests/GbtTemplates.Tests/TitleBlockModelTests.cs` & `JsonTests.cs`：GB 四区 30 行业独立手写预期表 + 工程通用目录一致性校验 + 900 行业切换 + 旧版 `settings.json`/`profiles.json` 脏字段负对照与新版 `建筑 审定` 正对照往返。

## 3. 送审前自检与宿主机确定性验证证据

- **Round 2 完整验证日志路径（未跟踪）**：`.agent/evidence/S2-r2.log`（含精确 `tree_ref`、双 TFM 产物字节数与 SHA-256）

### 3.1 机器命令验证证据（Round 2）

| 检查项 | 实测命令 | 退出码 | 关键输出摘要 | 结果 |
| --- | --- | :---: | --- | :---: |
| 双目标构建与产物零宿主 DLL 校验 | `powershell -File .\scripts\build-all.ps1` | `0` | `net48`（93,696 B, sha256 `acb1340f...`）+ `net8.0-windows`（92,672 B, sha256 `2fcf148d...`），均 `0 警告 0 错误`，零 Autodesk DLL | `PASS` |
| 双目标 xUnit 单测（正负对照） | `dotnet test tests\GbtTemplates.Tests\GbtTemplates.Tests.csproj -c Release` | `0` | `net8.0-windows`: 1,255/1,255 PASS（0 警告）；`net48`: 1,255/1,255 PASS（0 警告） | `PASS` |
| AutoCAD 2024 (`net48`) 真机自检 | `accoreconsole.exe /s ...` (`NETLOAD` + `GBTSELFTEST`) | `0` | `ReportLines=348, RESULT=PASS failures=0`, `..._GB4_v3` & `..._GEN_v3`（`acb1340f...`） | `PASS` |
| AutoCAD 2026 (`net8`) 真机自检 | `accoreconsole.exe /s ...` (`NETLOAD` + `GBTSELFTEST`) | `0` | `ReportLines=348, RESULT=PASS failures=0`, `..._GB4_v3` & `..._GEN_v3`（`2fcf148d...`） | `PASS` |
| Diff 格式洁净检查 | `git diff --check` | `0` | clean | `PASS` |

### 3.2 送审前人工/契约自核清单

- [x] `S2-R1-01`（旧版建筑残留 `审定` 串用）已通过 `SettingsVersion` + `SanitizeLegacyFields` 并在 `net48`/`net8.0-windows` 双 TFM 经 `GbtJson.DeserializeSettings`/`DeserializeProfiles` → `Normalize` → `ResolveSlots` → 切换往返公开路径完成正负对照验证
- [x] `S2-R1-02`（P2 审查包措辞）已修正为准确描述；`S2-R1-03`（P2 真机同名冲突对照）纳入 S6 自检深化备忘

## 4. Review History

- **Round 1（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A758137af-8363-4f35-b419-cb9117d7e2ad%3Adelegate-task%3A39fd3503-a5ed-4524-bab4-5c8fec3abb17` | `tree_ref=df0b5f546fdc8dc97bcc282283817071afc68932` | `verdict=review_failed`（`p0=0, p1=1, p2=2, open_blockers=["S2-R1-01"]`）
- **Round 2（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A758137af-8363-4f35-b419-cb9117d7e2ad%3Adelegate-task%3A246f5e21-0567-49d3-b06d-0d19152e3c42` | `tree_ref=fc80c3ff8807766f4567cbee9a7bd132ea95ec89` | `verdict=APPROVED`（`p0=0, p1=0, p2=0, scope_lock_applied=true, open_blockers=[]`）

## 5. Review Findings

| ID | 级别 | 位置（文件:行号） | 审查发现与反例 | 复审通过条件 | 状态 |
| --- | :---: | --- | --- | --- | :---: |
| S2-R1-01 | P1 | `GbtCatalog.cs:97`, `GbtTitleBlockModel.cs:125,285`, `GbtSettings.cs:169-170` | 旧版 v1.2 `建筑` 配置/方案若残留其他行业 `审定="张三"`，新版载入未区分旧版与新版导致 `张三` 进入新版 `建筑` GB 四区 `F04` 并在切换时被归档 | 区分旧版配置与新版配置：旧版建筑残留 `审定` 清理不得进入 `F04`，新版显式编辑的建筑 `审定` 经保存/重载/版式与行业往返完整保留；双 TFM 公开路径补齐正负对照 | CLOSED |
| S2-R1-02 | P2 | `TitleBlockModelTests.cs:117-126`, `S2-review-packet.md:51` | 审查包对工程通用预期表表述偏宽 | 已在审查包准确限定为“GB 四区独立手写预期表 + 工程通用目录一致性校验”（非阻塞备忘） | Addressed |
| S2-R1-03 | P2 | `GbtDrawing.cs:286-313`, `S2-r1.log:18-21` | 同名不兼容块 `_1` 退避真机对照留待后续补充 | 记录备忘，纳入 S6 升级自检覆盖（非阻塞） | Deferred to S6 |

## 6. Fix Map

| Finding ID | 修改文件与符号 | 修复要点（含结构不变量） | 新增/更新回归测试（公开路径） |
| --- | --- | --- | --- |
| S2-R1-01 | `src/GbtTemplates/GbtSettings.cs` (`CurrentSettingsVersion`, `SettingsVersion`); `src/GbtTemplates/GbtTitleBlockModel.cs` (`SanitizeLegacyFields`); `src/GbtTemplates/GbtJson.cs` (`DeserializeSettings`, `DeserializeProfiles`, `MapSettings`) | 反序列化入口直接检查原始 JSON 是否显式包含整型 `SettingsVersion >= 2`（忽略大小写、不依赖 C# 默认值）；缺失或 `< 2` 视为旧版 v1.2 配置并调用 `SanitizeLegacyFields` 仅保留当前行业 12 项目录键后升至版本 2；新版配置完整保留所有当前行业有效字段（含建筑 `审定`） | `tests/GbtTemplates.Tests/TitleBlockModelTests.cs` 新增 7 条双 TFM 正负对照测试（旧版 `settings.json`/`profiles.json` 建筑残留 `审定`/`批准` 与化工残留 `工程名称`/`比例` 清理 + 新版建筑 `审定="王工"` 序列化/重载/版式与行业往返保留），双 TFM 1,255/1,255 PASS |

## 7. Active Blockers

| ID | 级别 | 描述 | 解除条件 |
| --- | :---: | --- | --- |
| `BLK-S2-GATE` | Gate | 已获独立跨模型审查 `APPROVED`（R2） | CLOSED |
