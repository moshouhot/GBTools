# AGENTS.md — GBTools 国标标注模板跨模型治理规范

本仓库采用 **T3 Code 三方异族跨模型自动审查工作流**（Controller 主控 + Hyper-V VM Claude 操刀实现 + Host Codex 独立只读审查），所有模型、推理强度与阶段状态以 `meta/gate_status.json` 为唯一真相源，完整引擎规范与裁决判定式见 `.agent/reviewer-profile.md`。

## 项目范围与构建基线

- **目标宿主与编译线**：
  - **AutoCAD 2015–2024**：`net48` + `AutoCAD.NET.Core 20.0.1`（`ExcludeAssets="runtime"`），零第三方运行期 DLL 依赖（避免 `acad.exe` 缺少程序集绑定重定向导致加载失败）。
  - **AutoCAD 2025–2026**：`net8.0-windows` + `AutoCAD.NET.Core 25.0.0`（`ExcludeAssets="runtime"`）。
  - **BricsCAD 27**：通过 `-p:CadTarget=BricsCAD` 保留 `#if AUTOCAD ... #else ...` 共享源码条件编译（当前宿主机未安装 BricsCAD SDK，验收以 AutoCAD 双目标真机 + 纯逻辑单测 + BricsCAD 源码条件编译兼容为准，报告中须如实标注 BricsCAD 27 二进制未在宿主机实测）。
- **本机已验证实机宿主（`accoreconsole.exe`）**：
  - `net48`：`D:\Program Files\Autodesk\AutoCAD_2018.1.2\AutoCAD 2018\accoreconsole.exe`、`D:\Program Files\Autodesk\AutoCAD 2024.1.9\AutoCAD 2024\accoreconsole.exe`
  - `net8.0-windows`：`D:\Program Files\Autodesk\AutoCAD 2025.1.4\AutoCAD 2025\accoreconsole.exe`、`D:\Program Files\Autodesk\AutoCAD 2026.1.2\AutoCAD 2026\accoreconsole.exe`

## 跨模型自动审查规则

|状态机:允许值not_started→in_progress→implementation_complete→automated_gate_passed→independent_review_approved→promotion_allowed(有效review_failed且未超限时回退in_progress;异常/熔断/高危前停机/硬接力relay_due转halted并记halted_from与halt_reason);下阶段仅当上阶段lifecycle_state=promotion_allowed时解锁;cross-model approval_record与human_approval_records[]严格分离(含evidence_ref),严禁同族自批或伪造签批;每次跃迁后运行Test-GateStatus.ps1做确定性防漂移校验。
|异族跨模型约束:meta/gate_status.json(v3)须记录host_platform(t3)、profile_version、src_prefixes(["src/"])、relay_policy、controller(provider/instanceId/model/options/family/thread_id租约)、implementer(vm-claude三方配置)与default_reviewer(codex-gpt),family按底层模型slug厂商推导且始终满足controller.family!=default_reviewer.family且implementer.family!=default_reviewer.family;具体model/effort以meta/gate_status.json为唯一真相源(不在AGENTS.md硬编码重复模型名);主控全程固定单一模型(禁中途切模型击穿缓存),新开或接力主控须显式传modelSelection并核验租约;严禁并发拉起多个VM Claude任务(claudeRunsMost=1);严禁回退宿主机本地Claude(T3 claudeAgent);三方VM Claude编码遵循“同阶段修review续用stages.<id>.implementer_thread_id保热缓存,跨阶段必新开线程”,优先拆成5～8分钟中小切片(≤~400-600生产LOC),实在拆不开的重任务用-TimeoutSeconds 900-1200配-StallTimeoutSeconds 300(超时/停滞禁自动重试,先用-InspectThreadId -WatchHostPath只读探针);VM Claude影子目录默认禁用WebFetch/WebSearch,引入新外部SDK/库行为须先在宿主机完成探针并将实测API契约写入Brief或.agent/api-contract-<STAGE_ID>.md后再派发无Shell的vm-claude。
|最小验证:dotnet build src/GbtTemplates/GbtTemplates.csproj -c Release (双目标 net48 + net8.0-windows 0 errors，输出无 Autodesk 宿主 DLL) | dotnet test tests/GbtTemplates.Tests/GbtTemplates.Tests.csproj -c Release | 涉及 CAD 数据库/命令/自检阶段须加跑 AutoCAD 2024(net48) 与 AutoCAD 2026(net8.0-windows) accoreconsole.exe 实机自检 | git diff --check。
|送审前自检、基线与证据落盘:发起审查前主控须自核:1)文档每条“强制/禁止/安全/fail-closed”均有代码断言,且所有回归负对照与正对照经同一公开入口/共享校验函数执行(禁止绕过公开路径直调私有_helper);2)最小验证全绿;3)使用New-EvidenceSnapshot.ps1(自动读取meta/gate_status.json顶层src_prefixes)一键完成git add -N、生成含新增文件的tree_ref、分算生产代码与非生产代码行数、校验LF文本哈希与磁盘原始字节哈希并输出git diff --stat,写入审查包与未跟踪的.agent/evidence/<STAGE_ID>-r<N>.log;每阶段达promotion_allowed后打本地wip(<STAGE_ID>)检查点提交(终验统一整理)。
|跨模型自动审查(codex-gpt):按.agent/reviewer-profile.md第0节与第4节从meta/gate_status.json读取default_reviewer.model/effort(默认gpt-6.3-astra/medium兼顾精度与成本并防显微镜挑刺,仅用户显式要求或关键P0安全/持久化/核心契约争议时升档high;严禁复用旧审查会话):每条主控线程首次送审前调用一次orchestrator_capabilities,通过异步delegate_task(role=review,isolation=shared,options.reasoningEffort)派发;派发后结束本轮等完成通知(禁轮询);每轮前后须执行Invoke-WorktreeGuard.ps1 -Action snapshot|verify(覆盖git diff HEAD --binary、未跟踪文件、全部.agent/**及meta/gate_status.json与审查包SHA-256),除规范缓存白名单外出现任何改动立即转halted交人工检查。
|MVP威胁模型与非目标边界:1)不改成WPF/WebView/独立EXE或引入IFoxCAD等重型框架;2)不拆分成两套独立CAD业务源码;3)不支持AutoCAD 2013/2014或AutoCAD 2027(.NET 10)二进制兼容承诺;4)不引入联网服务/在线字体/云同步/数据库;5)不强制34个内置符号全部参数化或动态图块化;6)不要求支持任意比例表达式或完整CAD注释性对象体系;7)不宣称30个行业取得正式国标认证;8)不静默迁移/覆盖/删除已有DWG中的历史用户块、样式及属性;9)不把单机单次耗时(如10-16ms/63-99ms)作为跨机器硬门槛;10)不把无关风格重构、多进程恶意符号链接攻击或极端非单机对抗构造作为P1阻塞(一律记P2备忘);11)本机未安装BricsCAD 27 SDK时,不因缺少BricsCAD真机二进制运行报告而阻塞(但须保持#if AUTOCAD条件编译语义完整并在交付报告中如实披露未测边界)。
|裁决解析、自动闭环与Round 4强制双模型头脑风暴:审查员必须输出锚定实测file:line与反例的P0/P1/P2表格(无锚定项不得计入p0/p1/open_blockers;P2仅备忘不阻塞;非默认路径可选回调内调用方主动抛异常等合成边缘构造仅记P2)并在末尾附review-verdict JSON;主控使用Test-VerdictJson.ps1仅解析最后一个json块(含Round 2+须满足scope_lock_applied=true);所有轮次ref_id与tree_ref记入审查包Review History与meta/gate_status.json.rounds[],仅有效APPROVED写入approval_record;有效review_failed且未达cap时写Findings与Fix Map(遇≥2个耦合P0/P1或连续修改同一核心函数须先写≤5行结构不变量声明;Round 2+禁止为修测试时序随意扩张生产公开API,优先用internal接缝)→修复补测(正负对照共走公开路径)→更新证据→新开Round 2+范围锁定复审;达到初始cap(standard进入Round 4 / lite进入Round 3)且auto_recovery_used<max_auto_recoveries(默认1)时,**禁止主控自判simple_fix单修,必须自动并发拉起1轮Claude+Codex双模型只读头脑风暴**并评估consensus_status写入auto_recovery_records(mode=dual_brainstorm,含≥2个不同ref_ids):意见一致(aligned)且未破计划/高危红线则extra_rounds_authorized+=1并自动按共识落地+补跑1轮范围锁定复审(若该轮已闭合全部主缺陷仅残留p0=0、p1=1且estimated_loc<=20的局部尾项,允许在同条aligned记录附挂1次tail_polish自动补跑最终medium复审);意见分歧(divergent)则转halted(circuit_breaker_brainstorm_divergent)交人工判定;一致但需突破计划/触及高危闸门则转halted(circuit_breaker_needs_human_scope_decision);耗尽自愈仍失败(circuit_breaker_round_limit)或遇引擎/超时/工作区被改/无效JSON异常亦立即转halted交人工裁决(引擎故障与无效JSON不扣轮次;严禁自批)。
|切片、分级与自动干净线程接力:每片控制5～8分钟可写完、生产代码净增≤~400-600行(测试/配置单算);每过一关递增relay_policy.stages_completed_in_thread,达到max_stages_per_thread(2)且有剩余阶段时写.agent/handoff-<NEXT_STAGE>.md、将下阶段置halted(halt_reason=relay_due)并校验Test-GateStatus.ps1后,**自动**调用t3_thread_launch(显式传modelSelection+模板C)拉起新干净主控线程并对旧主控自身调用t3_thread_organize(action=settle)结束本轮,杜绝双主控并发。
|高风险人工闸门(两档均适用-必保留):执行以下高风险动作或命中stages.<id>.high_risk_gates中任一项**之前**必须立即转halted等待人工批准并将授权证据写入human_approval_records[]后方可继续:1)覆写或删除原始v1.2发布包目录或.zip归档;2)更改既有标注默认文字方向(DIMTIH/DIMTOH默认值);3)推送远端Git仓库(git push)或对外发布制品。
|审批权分级(档位A-自动推进):常规阶段门禁获有效跨模型APPROVED后,主控写入approval_record更新meta/gate_status.json将lifecycle_state置为promotion_allowed并自动推进下一阶段;仅在命中高风险人工闸门(执行前)或触发熔断时停机。

## v1.4 增量演进治理补充（2026-12-22 生效）

- **基线冻结与独立门禁**：`meta/gate_status.json`（v1.3.0 `S1`–`S6`）永久冻结零漂移；v1.4.0（`V14-S1`–`V14-S4`）以 `meta/v14_gate_status.json` 为唯一活动状态源，`src_prefixes` 为 `["src/", "installer/src/"]`，路线规划见 `docs/ROADMAP-v1.4-v2.0.md`。
- **每阶段启动前 Codex 行动计划（用户显式要求）**：每个功能阶段（`V14-S1`..`V14-S4`）开工前，先派发只读 Host Codex（`codex / gpt-6.3-astra / medium`，前后跑 `Invoke-WorktreeGuard.ps1`）基于当前源码给出具体行动计划落盘至 `.agent/plans/<STAGE_ID>-codex-plan.md`，再由 Gemini 主控执行宿主机前置探针并按中小切片（≤ ~400–600 生产 LOC）派发 Hyper-V VM Claude（`dispatch-vm-claude.ps1`）编码实现。
- **P0-Only 快速推进策略（用户显式授权覆盖 v1.4 审查门槛）**：v1.4 阶段门禁**放弃对 P1 和 P2 问题的修改，仅阻断 P0 缺陷**（编译/测试失败、核心功能不可用、崩溃、破坏注册表/用户数据/既有图纸或静默覆写、违反高风险与范围红线）。审查员仍须在报告与末尾裁决 JSON 中**如实登记** `p1`/`p2` 备忘数量（严禁将真实 P1 强行伪造成 `0`），但仅 `p0 > 0` 触发 `review_failed` 并列入 `open_blockers`；`p0 == 0` 且 `open_blockers == []` 即合法 `APPROVED`。v1.4 裁决统一由 `scripts/Test-V14VerdictJson.ps1` 做确定性校验，其余工作区防篡改、无自批、高风险人工闸门与接力纪律保持不变。
- **v1.4 范围边界**：全力打透 AutoCAD 2015–2026（含 `installer/` 独立 WPF+CLI 双入口安装器，输出 `artifacts/v1.4.0/GBTools安装器.exe`）；坚决不做批量打印；保留 `DIMTIH=1`/`DIMTOH=1` 默认值与原始 v1.2 归档不变。

## v1.5 增量演进与现代化改造治理补充（2026-12-22 生效）

- **基线冻结与独立门禁**：`meta/gate_status.json`（v1.3.0）与 `meta/v14_gate_status.json`（v1.4.0，已发布私有仓库与 `v1.4.0` Release）均**永久冻结零漂移**；v1.5.0（`V15-S1`–`V15-S4`）以 `meta/v15_gate_status.json` 为唯一活动状态源，`src_prefixes` 为 `["src/", "installer/src/", "tools/"]`，详细设计见 `docs/ROADMAP-v1.4-v2.0.md`。
- **治理模式延续（用户已批准）**：
  - 延续三方异族工作流（Gemini Neon High 主控 + Hyper-V VM Claude 操刀实现 + Host Codex 独立只读审查），严禁宿主机 `claudeAgent`，严守 `claudeRunsMost=1` 与“跨阶段必新开 VM Claude 线程、同阶段续用保热缓存”；
  - 每阶段（`V15-S1`..`V15-S4`）启动前必须先派发只读 Host Codex 生成源码锚定行动计划至 `.agent/plans/<STAGE_ID>-codex-plan.md`（前后执行 `Invoke-WorktreeGuard.ps1`）；
  - 延续 **P0-Only 快速推进策略**（放弃 P1/P2 修改，仅阻断 P0 缺陷，如实记录 `p1`/`p2` 备忘计数），统一由 `scripts/Test-V14VerdictJson.ps1` 与 `scripts/Test-V14GateStatus.ps1 -GateStatusPath meta/v15_gate_status.json` 校验；
  - 延续 `relay_policy.max_stages_per_thread = 2` 自动干净线程接力：`V15-S1` 与 `V15-S2` 完成后自动写 `.agent/handoff-V15-S3.md` 并调用 `t3_thread_launch` 拉起接力主控完成 `V15-S3` 与 `V15-S4`。
- **v1.5 现代化改造范围更新（覆盖旧 v1.3 MVP 第 1 条限制）**：
  - **允许并要求实现**：(1) 路线 1.5 编译态院标规则包内核与 `builtin-gb` 默认包（`V15-S1`）；(2) 通用三层属性映射引擎、企业自定义 DWG 图框/符号/缩略图挂载与“点选老图框建映射”向导（`V15-S2`）；(3) 独立院标管理器（`tools/` 下 WPF+CLI 双入口，支持 `.xlsx` 导入导出、标准 DWG 抽取与 `.gbtpack` 打包）及安装器 `--pack` 绑定（`V15-S3`）；(4) **AutoCAD 原生 Ribbon 选项卡 + 现代化 WPF 可停靠侧边栏（`PaletteSet`，跟随 `COLORTHEME` 暗/亮主题，保留旧 `GBT` WinForms 窗口与全套命令行向后兼容）**与 `IExtensionApplication` 无界面安全启停（`V15-S4`）。
  - **依赖与无界面安全红线**：可按需引入无 GPL 传递风险的实用组件（如纯托管 OpenXML / 轻量 `.xlsx` 读写），但严禁引入 IFoxCAD 等重型框架、严禁在线服务/云同步、严禁在插件输出目录泄漏 Autodesk 宿主 DLL；所有 AutoCAD `Ribbon`/`PaletteSet`/WPF 初始化必须先做宿主机双目标 API 探针并在 `accoreconsole.exe` 无界面模式下安全零崩溃降级；DWG 产出坚持 100% 原生 CAD 对象（零 Proxy Entity）。
  - **持续保留的高风险人工闸门**：不修改/删除原始 v1.2 归档；默认保持 `DIMTIH=1`/`DIMTOH=1` 兼容；坚决不做批量打印；不修改活机用户 HKCU AutoCAD 注册表；不执行未授权 `git push` 或对外发布。

## 轻装低耗模式切换授权（方案 A / `lean`，2026-12-23 用户生效 — 覆盖上方重型流程）

- **生效范围**：自当前在途切片（`V15-S4g`）完成后，本仓库后续全部开发、收尾与审查均切换至 **方案 A 轻装低耗模式**（详见 `F:\Nextcloud\project\agy cli插件\T3CrossModelWorkflow\references\lean-mode.md`），优先降低 Token 消耗与人工干预。
- **三池低耗分工**：
  - **宿主机主控（Gemini）**：直接完成全部常规编码、收尾脚本、文档、单测、双目标构建与 4 宿主 `accoreconsole.exe` 实机验证（不再把常规切片全部派发 VM Claude）；
  - **VM Claude（`dispatch-vm-claude.ps1`）**：仅用于确需攻坚的复杂核心模块或高设计感 UI（优先 `-Mode full` 自测闭环，英文简报 ≤ 30 行，同项目单并发，每 3–4 切片换新线程，严禁回退宿主机 `claudeAgent`）；遇 429/限流不停机，直接由主控接手实现并交 Codex 终审；
  - **Host Codex（`codex / gpt-6.3-astra / medium`，异步新开只读 `delegate_task`）**：仅做阶段末极简 `git diff` P0 终审，**不再写长篇前置行动计划**。
- **零官僚文档与 2 轮封顶终审**：
  - **停用**手写 12 KB `REVIEW_PACKET.md`、`New-EvidenceSnapshot.ps1`、`Invoke-WorktreeGuard.ps1`、`Test-V14VerdictJson.ps1`、`Test-V14GateStatus.ps1` 及 71 KB `.agent/reviewer-profile.md` 全量加载；
  - 送审前用 `git status --porcelain` 记快照（审查后核对只读零修改），给 Codex 的审查 prompt 压在 **≤ 20 行**（仅给 `git diff <base>..HEAD` + 5 行真实构建/测试/4 宿主自检结果 + 本阶段红线，严格 P0-Only，附 `file:line`，P1/P2 仅一句话备忘不阻塞）；
  - **最多 2 轮封顶**（R1 全审 → 只修 P0 → R2 仅审修复 diff）；R2 无硬性 P0 即 `git commit -m "wip(<STAGE>): ..."` 自动推进，小瑕疵记 TODO（取消 R3/R4 脑暴与熔断）；冻结的 `meta/gate_status.json` 与 `meta/v14_gate_status.json` 继续保持零漂移。
- **持续保留的 3 条硬人工红线**：不修改/删除原始 v1.2 归档；默认保持 `DIMTIH=1`/`DIMTOH=1` 兼容且不修改活机用户 HKCU AutoCAD 注册表；不执行未授权 `git push` 或对外发布（另连续 2 轮无法编译/核心测试通过时停机问人）。

## 默认双平台同步发布约定（GitHub + Gitee，2026-12-23 生效）

- **默认双远端同步**：在获得用户授权执行 `git push`、打 Tag 或发布/更新 Release 时，**默认同步更新 GitHub（`origin`: `https://github.com/moshouhot/GBTools.git`）与 Gitee（`gitee`: `https://gitee.com/ilangel/GBTools.git`）双平台**，保持两端的 `main` 分支、版本 Tag、Release 正文与压缩包附件完全一致，无需每次单独提醒。
- **凭证安全红线**：`.git/config` 仅保留纯净 HTTPS 仓库 URL，严禁将 Gitee 私人令牌或任何凭据写入配置文件、脚本、文档或 Git 历史；需要 Gitee 私人令牌执行推送或 Release API 更新时，统一通过 T3 `request_secret` 安全卡片（`delivery: "file"`）获取，仅在当次命令内存中读取并于结束前删除临时凭据文件。
