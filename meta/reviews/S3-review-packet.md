# S3 设计契约与独立审查包（State Lifecycle Separation & Safe Profile Persistence）

## 1. 阶段状态与边界声明

- **当前阶段**：`S3`（State Lifecycle Separation & Safe Profile Persistence）
- **状态机当前值**：`promotion_allowed`（`independent_review_approved = true`）
- **状态真相文件**：`meta/gate_status.json`
- **审查引擎配置源**：`.agent/reviewer-profile.md`
- **阶段 Diff 基线（`base_ref`）**：`d45bb64ea0c89610c339be42fcbdb7befd3cd9fd`
- **本轮树快照（`tree_ref`）**：以本轮证据日志 `.agent/evidence/S3-r2.log` 及委派简报为准
- **上轮树快照（`prev_round_ref`）**：`b38a211fcb267c1ccdf5e7049c5eb81b368ec6c3`
- **本阶段高风险闸门（`high_risk_gates`）**：`[]`
- **本阶段范围内（In Scope）**：
  - `GB-08`：严格分离 UI 草稿 / 最近已提交图框设置（`LastAppliedFrame`） / 最近已提交标注样式目标（`LastAppliedDimStyle`）；仅当 `ApplyDimStyle` 或 `ApplyAll`（且 `ApplyDimStyle=true`）在 CAD 事务提交成功后才更新 `LastAppliedDimStyle`；插入符号、点选取消（`Esc`）、载入方案或恢复默认后关闭窗口、执行失败均不得污染 `GBTRESTYLE`/`GBTRESTYLEALL` 目标；首次运行无历史标注样式时显式安全拒止；`GbtActions.Execute` 仅在 `tr.Commit()` 之后写入成功日志；兼容旧版 v1.2/S2 扁平 `settings.json` 自动迁移。
  - `GB-13`：`GbtStateStore` 返回显式成功/错误结构（写盘失败绝不弹窗提示“已保存”）；损坏/不可读的 `profiles.json` 绝不静默当空字典覆盖（保留原文件完整字节并向界面与调用方明确报错）；`settings.json` 损坏时读操作不覆盖，后续成功提交先按原字节备份 `.corrupt.<timestamp>.bak`（备份失败则拒绝覆盖）；所有写入采用同目录唯一临时文件 `Flush(true)` + `File.Replace`/`File.Move` 原子替换并清理 `.tmp`；以按目录路径 SHA-256 派生的跨进程命名 `Mutex` + 重载合并保证多 CAD 实例并发保存不同方案均保留。
- **明确不做（Out of Scope，禁止审查员以此阻塞）**：
  - `GB-09` / `GB-10` / `GB-11` / `GB-12` / `GB-16`（归 S4：`GBTRESTYLE` 0 标注零写入与 `UsePickSet`、`GBTBUILD` 非覆写、`DIMZIN` 尾零控制与注释清理）、`GB-14` / `GB-20`（归 S5）、`GB-15`（归 S6）、BricsCAD 27 本机二进制实测。

## 2. 设计与实现摘要（Design & Contract）

- **核心模块与文件**：
  - `src/GbtTemplates/GbtStateStore.cs`（新增，无 CAD 依赖）：承载 `GbtAction` 枚举、`GbtPersistedState`（`CurrentStateVersion = 3`，三槽分离与纯逻辑 `ApplyCommittedAction`）、显式结果类型及 `GbtStateStore`（命名互斥锁、同目录原子落盘、只读文件前置/异常拒止、严格 UTF-8 字节解码 `TryReadStrictUtf8` 区分编码损坏与普通 I/O 错误、损坏文件保护与重载合并）。
  - `src/GbtTemplates/GbtJson.cs`：新增 `SerializeState`、`TryDeserializeState`（严格识别旧版扁平设置：零 v3 槽位键且至少 1 个有效 `GbtSettings` 键）、`TryParseProfilesStrict`；`net48` 严格路径采用零依赖 RFC 8259 递归下降解析器 `StrictJsonParser`（保持文档键序、最大深度 64、拒绝未加引号键名/单引号/注释/尾随逗号/前导零/非法转义与孤立代理项），与 `net8.0-windows` `JsonDocument.Parse` 行为一致。
  - `src/GbtTemplates/GbtActions.cs`、`GbtCommands.cs`、`UI/GbtForm.cs`、`GbtSettings.cs`、`Draw/GbtDrawing.cs`：事务提交后记录日志、执行成功后落盘、首次运行及损坏配置安全拒止、UI 草稿隔离与方案失败显式报错。
  - `tests/GbtTemplates.Tests/StateStoreTests.cs` & `GbtTemplates.Tests.csproj`：全公开入口覆盖 GB-08 状态矩阵、首次运行、旧版迁移、损坏/只读保护、原子写与并发重载合并，及 Round 2 新增 S3-R1-01/02/03 全套双 TFM 负对照与正对照回归。

## 3. 送审前自检与宿主机确定性验证证据

- **Round 2 完整验证日志路径（未跟踪）**：`.agent/evidence/S3-r2.log`（含精确 `tree_ref`、双 TFM 产物字节数与 SHA-256、diff 统计）

### 3.1 机器命令验证证据（Round 2）

| 检查项 | 实测命令 | 退出码 | 关键输出摘要 | 结果 |
| --- | --- | :---: | --- | :---: |
| 双目标构建与产物零宿主 DLL 校验 | `powershell -File .\scripts\build-all.ps1` | `0` | `net48`（112,128 B, sha256 `9735b0a1...`）+ `net8.0-windows`（106,496 B, sha256 `fd9f8167...`），均 `0 警告 0 错误`，零 Autodesk DLL | `PASS` |
| 双目标 xUnit 单测（正负对照） | `dotnet test tests\GbtTemplates.Tests\GbtTemplates.Tests.csproj -c Release` | `0` | `net8.0-windows`: 1,321/1,321 PASS（0 警告）；`net48`: 1,321/1,321 PASS（0 警告） | `PASS` |
| AutoCAD 2024 (`net48`) 真机自检 | `accoreconsole.exe /s ...` (`NETLOAD` + `GBTSELFTEST`) | `0` | `Lines=348, RESULT=PASS failures=0`, `..._GB4_v3` & `..._GEN_v3`（`9735b0a1...`） | `PASS` |
| AutoCAD 2026 (`net8`) 真机自检 | `accoreconsole.exe /s ...` (`NETLOAD` + `GBTSELFTEST`) | `0` | `Lines=348, RESULT=PASS failures=0`, `..._GB4_v3` & `..._GEN_v3`（`fd9f8167...`） | `PASS` |
| Diff 格式洁净检查 | `git diff --check` | `0` | clean | `PASS` |

### 3.2 送审前人工/契约自核清单

- [x] `S3-R1-01`（空对象/无关对象/缺版本三槽对象禁止误迁移）、`S3-R1-02`（严格 UTF-8 字节解码拒止非法字节不替换 `U+FFFD`）、`S3-R1-03`（`net48` 零依赖 RFC 8259 严格解析与 `net8` 一致）均已修复并通过公开 `GbtStateStore` 入口双 TFM 正负对照验证
- [x] 未扩张生产公开 API 签名，保持零运行期外部 DLL，全部修改/新增文件均为 UTF-8 无 BOM + LF
- [x] 未触碰 S1/S2 冻结契约、未触碰 S4–S6 范围、未触碰高风险人工闸门

## 4. Review History

- **Round 1（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A98cf9df0-fdaa-4e01-8f00-afe805e34139%3Adelegate-task%3A904aacb2-6145-4ede-978f-48597f0412d8` | `tree_ref=b38a211fcb267c1ccdf5e7049c5eb81b368ec6c3` | `verdict=review_failed`（`p0=0, p1=3, p2=0, open_blockers=["S3-R1-01","S3-R1-02","S3-R1-03"]`）
- **Round 2（2026-12-21）**：`codex-gpt/gpt-6.3-astra-medium` | `ref_id=node:delegated-task:command%3Amcp%3A98cf9df0-fdaa-4e01-8f00-afe805e34139%3Adelegate-task%3A4ea161b8-ca56-4eda-986a-a8cecbab6ea7` | `tree_ref=4b30e5d38854c99dcb0b535c32e647d56712ae62` | `verdict=APPROVED`（`p0=0, p1=0, p2=0, scope_lock_applied=true, open_blockers=[]`）

## 5. Review Findings

| ID | 级别 | 位置（文件:行号） | 审查发现与反例 | 复审通过条件 | 状态 |
| --- | :---: | --- | --- | --- | :---: |
| S3-R1-01 | P1 | `GbtJson.cs:101-110,204-223,481-490`; `GbtStateStore.cs:185-194` | 缺少 `StateVersion` 即无条件迁移为旧版扁平 `GbtSettings`，导致 `{}`、无关对象或缺失 `StateVersion` 的三槽对象伪造默认 `LastAppliedFrame`/`LastAppliedDimStyle` | 仅当对象不含 v3 槽位键且包含至少一个有效 `GbtSettings` 键时才允许旧版迁移；空对象/无关对象/缺失版本三槽对象一律判损坏，不生成已应用目标并在覆盖前原字节备份 | CLOSED |
| S3-R1-02 | P1 | `GbtStateStore.cs:118,203-210,297-303,314-326` | 读盘使用不抛异常的 `UTF8Encoding(false)`，非法 UTF-8 字节（如 `7B 22 FF 22 3A 7B 7D 7D`）被静默替换为 `U+FFFD` 后可继续解析并在后续保存时永久覆写原文件 | 读盘改用严格 UTF-8 解码（容许合法 UTF-8 BOM，对非法字节抛 `DecoderFallbackException` 判 `IsCorrupt=true`），区分编码损坏与普通 I/O 错误，验证原字节保护与备份 | CLOSED |
| S3-R1-03 | P1 | `GbtJson.cs:173-188,446-470`; `GbtStateStore.cs:282-303` | `net48` 严格读取仍调用宽松 `JavaScriptSerializer.DeserializeObject`，接受 `{A:{Scale:2}}` 等非法 JSON，与 `net8` `JsonDocument.Parse` 行为不一致 | 不引入额外运行期 DLL 的前提下，使 `net48` 严格读取与 `net8` 一致执行 RFC 8259 严格语法拒止，并补充双 TFM 公开入口负对照与正对照回归 | CLOSED |

## 6. Fix Map

**结构不变量（S3-R1-01 / S3-R1-02 / S3-R1-03 耦合边界，≤5 行）**：
1. 原始文件字节须先通过严格 UTF-8 解码（容许合法 UTF-8 BOM，非法字节一律判 `IsCorrupt=true`，绝不产生 `U+FFFD` 静默替换）。
2. 双 TFM（`net48` 与 `net8.0-windows`）严格入口须一致执行 RFC 8259 JSON 语法解析，拒绝未加引号键名、单引号、注释、尾随逗号、前导零与非对象根。
3. 旧版扁平 `settings.json` 迁移仅在缺失 `StateVersion`、零 v3 槽位键且至少存在 1 个有效 `GbtSettings` 键时生效；空对象/无关对象/缺版本 v3 对象一律判损坏。
4. 损坏 `profiles.json` 拒绝一切写入并保留原字节；损坏 `settings.json` 不返回标注目标并在下次成功提交前原字节备份。

| Finding ID | 修改文件与符号 | 修复要点（含结构不变量） | 新增/更新回归测试（公开路径） |
| --- | --- | --- | --- |
| S3-R1-01 | `src/GbtTemplates/GbtJson.cs` (`TryDeserializeState`, `StateSlotNames`, `SettingsPropertyNames`) | 无 `StateVersion` 时先拒止含任一 v3 槽位键（忽略大小写）的对象，再要求至少存在 1 个可写 `GbtSettings` 属性名，否则直接判损坏 | `tests/GbtTemplates.Tests/StateStoreTests.cs` 新增 6 组缺版本/空对象/无关对象/三槽对象负对照（验证 `LoadState`/`TryLoadLastAppliedDimStyle`/`CommitAction` 备份）及大小写旧版扁平正对照 |
| S3-R1-02 | `src/GbtTemplates/GbtStateStore.cs` (`StrictUtf8`, `TryReadStrictUtf8`, `ReadState`, `ReadProfiles`) | 使用 `File.ReadAllBytes` 读原始字节（区分 I/O 失败与编码损坏），跳过可选 UTF-8 BOM 后以 `new UTF8Encoding(false, true)` 严格解码，捕获 `DecoderFallbackException` 标 `IsCorrupt=true` | `tests/GbtTemplates.Tests/StateStoreTests.cs` 新增 `7B 22 FF 22 3A 7B 7D 7D`、设置非法 UTF-8 字节与截断多字节序列负对照 + 合法 UTF-8 BOM/无 BOM 中文正对照 |
| S3-R1-03 | `src/GbtTemplates/GbtJson.cs` (`StrictJsonParser`, `StrictObject`, `TryParseRoot`, `TryReadSettingsStrict`) | `net48` 严格入口改用零依赖 RFC 8259 递归下降解析器（保序、深度上限 64、严格数字/字符串/转义/代理项校验，拒绝 `{A:{Scale:2}}` 等非法语法）；`net8` 捕获全部解析异常防孤立代理项漏抛 | `tests/GbtTemplates.Tests/StateStoreTests.cs` 新增 22 组非 RFC 8259 语法（含 `{A:{Scale:2}}`、单引号、注释、尾随逗号、前导零、尾部垃圾、超深度嵌套）双文件负对照 + 合法复杂 JSON（含中文、转义、科学计数法、`/Date(123)/`、重复键覆盖）正对照；双 TFM 1,321/1,321 PASS |

## 7. Active Blockers

| ID | 级别 | 描述 | 解除条件 |
| --- | :---: | --- | --- |
| `BLK-S3-GATE` | Gate | 已获独立跨模型审查 `APPROVED`（R2） | CLOSED |
