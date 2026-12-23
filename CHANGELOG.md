# GBTools 更新日志（相对 v1.2 原版优化总结）

## v1.5.0 (2026-12-23)

在 v1.4.0 基础上，**v1.5.0** 落地路线 1.5 编译态院标规则包引擎、企业 DWG 图框/符号三层属性映射、独立院标管理器与安装器 `--pack` 绑定、AutoCAD 原生 Ribbon 选项卡与暗/亮主题 WPF 可停靠侧边栏，以及规则包驱动的非破坏洗图。插件程序集版本升级为 `1.5.0.0`；完整保留经典 `GBT` WinForms 窗口、全套既有命令行与默认 `DIMTIH=1`/`DIMTOH=1` 兼容。

### 1. 院标规则包运行时内核（V15-S1）
- **编译态 Standard Pack 加载与校验**：内置 30 行业迁移为 `builtin-gb` 默认包（150 套预设零漂移）；支持从本地目录或内网 UNC 共享目录增量异步同步，按版本原子缓存至 `%LocalAppData%\GBTools\packs`，离线/异常时安全回退。
- **管理命令与自检第 9 节**：新增 `GBTPACK`、`GBTPACKSYNC`，`GBTSELFTEST` 新增第 9 节验证 `builtin-gb` 与外部院标包隔离作用域。

### 2. 企业图框/符号挂载与三层属性映射（V15-S2）
- **通用三层属性映射引擎**：统一解析 `GBTools` XData、块名与属性 Tag/Prompt 规则，兼容历史 v1.2–v1.4 块及企业自定义老图框。
- **点选建映射与外部 DWG 资源**：新增 `GBTMAP`（点选图纸已有图框建立映射规则）与 `GBTRESOURCE`（安全校验 SHA-256、路径遍历与 Proxy Entity 后插入企业 DWG 图框/符号，支持预生成 PNG 缩略图）；`GBTSELFTEST` 新增第 10 节。

### 3. 独立院标管理器与安装器 `--pack` 绑定（V15-S3）
- **`GBTools院标管理器.exe`（`tools/`，WPF + CLI 双入口）**：纯托管 OOXML `.xlsx` 图层/样式/专业双向导入导出（零 Office 依赖）、标准 DWG 只读反向抽取（配合插件 `GBTEXPORTPACK` 命令与自检第 11 节）、规则校验与一键编译发布目录 / `.gbtpack` 归档。
- **安装器事务性 `--pack` 绑定**：`GBTools安装器.exe` 支持通过 GUI 或 `install --pack <目录|.gbtpack>` 为受管实例绑定企业标准包；记录历史指针备份与解包文件 SHA-256 清单，指针不可读时拒绝静默丢弃恢复责任，卸载清理前严格核验目录归属并完整保护用户新增或修改的文件。

### 4. 原生 Ribbon、WPF 可停靠侧边栏、院标洗图与统一交付（V15-S4）
- **无界面安全生命周期（`GbtExtensionApp`）**：升级至 `AutoCAD.NET 20.0.1`（`net48`）与 `AutoCAD.NET 25.0.1`（`net8.0-windows`）（`ExcludeAssets="runtime"`，输出零宿主 DLL），全部 Ribbon/PaletteSet/WPF 类型隔离在 `IsHeadlessHost()` + `[MethodImpl(NoInlining)]` 桌面边界内，确保 `accoreconsole.exe` 零崩溃。
- **AutoCAD 原生“国标工具”Ribbon 与暗/亮主题 WPF `PaletteSet`**：新增 `GBTRIBBON`（4 分组纯矢量图标、幂等挂载、`WSCURRENT` 自动恢复）与 `GBTPANEL`（固定 GUID `D47E9D7B-514A-4B2C-8F8D-1E7B6A9C3F10`、跟随 `COLORTHEME` 暗/亮切换、34 内置符号/企业资源缩略图/专业图层搜索），通过文档绑定单次动作队列 `GBTUIACTION` 安全执行真实 CAD 业务，绝不在 WPF 回调中直接开启 CAD 事务。
- **规则包驱动的非破坏洗图（`GBTRESTYLE` / `GBTRESTYLEALL`）**：新增纯逻辑 `GbtRestylePlan`，外部院标包严格应用包内标注预设与字体并拒绝切包后不支持的专业；同名自定义样式绝不覆盖，改用确定性退避名称并跨次复用；仅迁移明确的 `"GBT-标注"` 或指定有效专业层，绝不猜测任意企业层名；保留零目标零写入、锁定/冻结层跳过、普通块定义隔离与 `DIMTIH=1`/`DIMTOH=1` 默认值。
- **统一四文件本地交付与第 12 节四宿主终验**：新增 `scripts\build-v15-release.ps1` 与 `scripts\test-v15-hosts.ps1`，构建 `artifacts\v1.5.0\`（`GBTools安装器.exe`、`GBTools院标管理器.exe`、`net48\GbtTemplates.AutoCAD.dll`、`net8.0-windows\GbtTemplates.AutoCAD.dll`）；`GBTSELFTEST` 新增第 12 节（`12A`–`12H`，33 项断言）。
- **验证**：双目标插件与 WPF STA 单测 `2,758 × 2`、院标管理器单测 `240/240`、安装器单测 `146/146`、安装器交付黑盒 `17/17` 与管理器交付黑盒全绿；AutoCAD 2018 / 2024（`net48`）与 AutoCAD 2025 / 2026（`net8.0-windows`）四宿主加载 `artifacts\v1.5.0\` 最终 DLL 串行运行 `GBTSELFTEST` 第 0–12 节全部 `RESULT=PASS failures=0`。未测边界：BricsCAD 27 二进制未在宿主机实测（源码保持条件编译兼容），交互式桌面 AutoCAD 的 Ribbon/PaletteSet 点击停靠与高 DPI 视觉抽查需在桌面环境人工确认。

## v1.4.0 (2026-12-22)

在 v1.3.0 基础上，**v1.4.0** 增加安装器交付、带属性符号与自动编号、加长幅面与布局纸空间出图、可选标注文字方向、TTF/SHX 中文字体双轨及专业基础图层。插件程序集版本为 `1.4.0.0`；设置文件版本（`SettingsVersion = 2`、状态 v3）不变，旧设置可直接载入。

### 1. 安装器（V14-S1）
- **`GBTools安装器.exe` 图形界面 + 命令行双入口**：为 AutoCAD 2015–2026 各实例在 HKCU 登记 `Applications\GBTools` 按需加载项（`info` / `list` / `install` / `uninstall` / `recover`，默认只预览，`--apply` 才写入），首次安装完整备份原注册项、失败即回滚、中断可恢复，检测到外部修改时拒绝覆盖；`--demo-dir` 隔离演示模式不访问真实注册表。
- **三件套交付目录** `artifacts\v1.4.0\`：安装器 + `net48` / `net8.0-windows` 两份插件 DLL，必须整体保留。安装器运行期不硬编码插件版本。
- **构建与交付检查核验真实插件版本**：`scripts\build-installer.ps1` 在替换输出目录前检查两份暂存 DLL 的 `AssemblyVersion` / `FileVersion` 及安装器 `info` 报告的版本，均须等于 `GbtTemplates.csproj` 的 `AssemblyVersion`（可用 `-ExpectedPluginVersion` 指定）；`installer\tests\check-delivery.ps1` 新增 `V01` 用例做同样核验。

### 2. 带属性符号与自动编号（V14-S2）
- **17 个 `_v3` 属性符号**（21 个属性、9 个可递增编号）：编号/文字改为原生 `AttributeDefinition` / `AttributeReference`，可在窗口中编辑；同名不兼容 `_v3` 块退避为 `_v3_1`，旧 `_v1` / `_v2` 块不改动。
- **连续插入与自动递增**：每次插入事务提交成功后才递增，Esc/回车结束并保留已提交实例；不影响“最近一次套用”的图框与标注状态。

### 3. 加长幅面、框选套框与布局纸空间（V14-S3）
- **10 种加长幅面**（`A0+1/4`、`A0+1/2`、`A1+1/4`、`A1+1/2`、`A2+1/2`、`A3×3`、`A3×4`、`A4×3`、`A4×4`、`A4×5`，按表列毫米值），标题栏块名使用 CAD 安全代号；`GBTBUILD` 仍为 30 × 5 = 150 套样式。
- **`GBTBOXFIT` 框选智能套框**：只读计算所选范围，避开 180×56 标题栏推荐图幅、方向与比例；窗口中提供同功能按钮；仅模型空间。
- **布局纸空间 1:1 出图与可选比例视口**：模型空间按 1:N 绘制，布局纸空间按 1:1 绘制，可选创建 1:N 视口（默认不创建）；浮动模型空间与英寸单位页面设置明确拒绝，不切换空间、不改页面设置。
- **`GBTOOLS` XData**：新图框在底边线上写入版本化的扩展数据，严格校验后用于识别；旧版未标记图框保持原样。

### 4. 标注方向、中文字体、专业图层与自检（V14-S4）
- **可选标注文字方向**：新增“标注文字沿尺寸线排列”（默认不勾选 → `DIMTIH=1`、`DIMTOH=1`，与 v1.3 相同；勾选 → `0/0`），贯通界面、方案、持久化与绘图；旧配置缺字段按水平处理；`GBTBUILD` 新建样式恒为 `1/1` 且不覆盖已有样式。
- **TTF / SHX + 大字体双轨**：TTF（默认仿宋 → `GBT-仿宋`）或 SHX（默认 `simplex.shx` + `gbcbig.shx` → `GBT-中文-SHX`），贯穿标注样式、标题栏与属性符号。已有同名但字体不同的文字样式绝不改写，改用 `_1` 后缀并复用；属性文字样式不一致的块同样退避。只在本机查找字体，缺字体时按 SHX → 备用大字体 → TTF 回退并在命令行说明原因，全部缺失时写入前拒绝；不在线下载字体。
- **`GBTLAYERS` 专业基础图层**：每个行业 10 个 `GBT-*` 图层（8 个通用 + 2 个行业），只补建缺失层，已有层（含锁定/冻结/关闭）只读跳过，不改 `CLAYER`；缺线型回退 `Continuous` 并说明；窗口按钮与命令共用同一事务。内置配色/线宽为项目约定，不宣称标准认证。
- **`GBTSELFTEST` 新增第 6–8 节**：文字方向往返与 `GBTBUILD` 基线、TTF/SHX 共存与同名保护、缺字体回退与拒绝、标题栏和属性符号 TTF → SHX → TTF 往返及另存重读、专业图层逐项回读/幂等/自定义层保护/缺线型/当前图纸事务回滚；空白图纸保护增加 `GBT-*` 文字样式检查。
- **验证**：已完成双目标插件单测（`2,363 × 2`）、安装器单测（`88/88`）、交付黑盒检查（`16/16`，含两份 `1.4.0.0` DLL 版本核验），以及 AutoCAD 2018 / 2024（`net48`）与 2025 / 2026（`net8.0-windows`）四版本 `accoreconsole.exe` 实机 `GBTSELFTEST` 全绿（`failures=0`）；BricsCAD 27 源码条件编译保持兼容但未实测二进制，完整桌面 GUI 高 DPI 视觉抽查留待人工交互确认。

## v1.3.0 (2026-12-21)

相对原始 **v1.2**（仅面向 AutoCAD 2026 / BricsCAD 27 `.NET 8`），**v1.3.0** 完成了跨版本工程化升级、状态与标题栏数据模型重构、非破坏式批处理语义修正、符号几何与预览精度修复及全量提交回读自检体系建设。

### 1. 跨版本宿主与构建体系（S1：`GB-05` / `GB-06` / `GB-07`）
- **单源码双目标覆盖 AutoCAD 2015–2026**：新增 `net48`（`AutoCAD.NET.Core 20.0.1`）+ `net8.0-windows`（`AutoCAD.NET.Core 25.0.0`）双目标构建，输出目录零运行期第三方/Autodesk 宿主 DLL；保留 `-p:CadTarget=BricsCAD` 共享源码条件编译（`#if AUTOCAD ... #else ...`）。
- **新增一键构建与无 CAD 双目标单元测试**：提供 `scripts/build-all.ps1` 与 `tests/GbtTemplates.Tests`（xUnit，双 TFM 1,755 项测试），同时统一规范比例解析（`1:0.001`–`1:100000`、`decimal` `AwayFromZero` 精确舍入、非法文本拒止不静默回退 `1:1`）与图框适配校验（有标题栏内框 `≥ 180×56 mm`、无标题栏 `≥ 20×20 mm`，越界/NaN 边距防崩溃）。

### 2. 行业切换与确定性标题栏模型（S2：`GB-01` / `GB-02` / `GB-03` / `GB-04`）
- **30 行业 × 2 版式确定性槽位映射**：新增纯逻辑 `GbtTitleBlockModel`，显式映射 30 个行业的工程通用（12 栏）与 GB 四区（10 栏，含建筑 `F04=审定`、测绘 `测量/绘图/检查/审定` 等差异化角色），`比例` 栏始终派生自当前比例。
- **按行业隔离字段与旧版脏数据净化**：引入 `DisciplineFields` 与 `SettingsVersion = 2`，切换行业不再串栏丢值；载入旧版 v1.2 配置文件时自动按当前行业目录净化历史跨行业残留键。
- **`_v3` 标题栏块结构校验与 `_1` 安全退避**：标题栏块升级至 `_v3`，插入前校验同名块属性 Tag/Prompt 结构；若图纸中已有不兼容同名块，绝不覆写或误复用，自动退避新建 `_v3_1` / `_v3_2`…。

### 3. 状态生命周期分离与安全持久化（S3：`GB-08` / `GB-13`）
- **`settings.json` v3 三态分离与提交后落盘**：拆分为 `LastUiSettings`（窗口草稿）、`LastAppliedFrame`（最近实际插入图框）、`LastAppliedDimStyle`（最近实际应用标注样式）；仅在 CAD 事务 `Commit()` 成功后才更新“已套用”状态与日志。
- **首次使用安全拒止**：无已套用记录时，`GBTQ` / `GBTRESTYLE` / `GBTRESTYLEALL` 明确拒绝并提示，不再静默用出厂默认值改图。
- **强健的跨 TFM JSON 与原子落盘**：`net48` 新增零外部依赖 RFC 8259 严格 JSON 解析器与严格 UTF-8 解码，行为与 `net8.0-windows` 一致；同目录临时文件原子替换 + 跨进程命名 `Mutex` 合并写入；`settings.json` / `profiles.json` 损坏时原样备份并拒绝静默覆写。

### 4. 标注样式与批处理命令语义修正（S4：`GB-09` / `GB-10` / `GB-11` / `GB-12` / `GB-16`）
- **`GBTRESTYLE` / `GBTRESTYLEALL` 非破坏式与零标注零写入**：复用已有同名样式且绝不覆写定义、不改当前标注样式；0 个可修改标注时不向数据库写入任何内容。
- **支持先选后命令（Pickfirst）与锁定图层保护**：`GBTRESTYLE` 增加 `CommandFlags.UsePickSet`，先以 `OpenMode.ForRead` 检查对象类型与图层锁定状态再按需 `UpgradeOpen()`，平滑跳过非标注对象与锁定图层标注。
- **`GBTBUILD` 默认非覆写**：仅补建 150 套样式中缺失的部分，完整保留图纸中已自定义的 `GBT-*` 样式，不改变当前标注样式。
- **显式控制小数尾零（`DIMZIN`）**：新增 `DimSuppressTrailingZeros`（默认 `true` => `DIMZIN=8`，取消勾选 => `DIMZIN=0` 保留尾零如 `25.00`），贯通界面、持久化与绘图；修正 `Dimtih`/`Dimtoh` 注释并严格保持默认 `true` 不变。

### 5. 符号几何修复与图框预览精度（S5：`GB-14` / `GB-20`）
- **修复 3 个缺陷符号并升级 `_v2` 块版本**：新增纯逻辑 `GbtSymbolGeometry` 单一真相源，修复 `valve`（左右闭合镜像对称标准领结）、`sprinkler`（移除 `(0,9)->(0,5)` 重叠线段）、`pile`（编号 `"1"` 移至圆外与十字丝外 `(5.2, 2.5)`）；仅这 3 个符号升级 `_v2`，其余 31 个保持 `_v1`，历史图纸中的 `_v1` 块不被静默覆写。
- **真实比例图框预览与实时告警**：新增 `GbtPreviewLayout` 与 `BuildForFormInput`，取消 `Math.Min` 缩小标题栏掩盖溢出的行为，真实比例绘制并红色告警溢出/塌陷/非法比例（实时响应表单比例输入且不污染已确认比例）；区分 `ShowOuterBorder` 外边界开关；工程通用版式按真实 6 行网格绘制。

### 6. 升级跨版本自检与四版本实机验证（S6：`GB-15`）
- **首次写入前只读空白图护卫**：执行 `GBTSELFTEST` 前先只读检测布局实体、`GBT-*` 样式、`GBT_*` 块及 `GBT-*` 图层，非空白图或含自定义 `GBT-*` 样式的企业模板零写入立即拒绝。
- **全项提交后新事务真实回读**：覆盖零标注洁净表零写入、150 套样式与 `DIMZIN` 8↔0、`GBTBUILD` 保留自定义、150 种图框组合隔离侧库真实提交回读（附缺线负对照）、跨行业非零原点缩放 GB 四区与属性坐标落点、不兼容 `_v3` 块 `_1` 退避、34 符号块引用与 `_v2` 几何、预选集 `GBTRESTYLE` 与锁定图层跳过。
- **报告新鲜度指纹与写入失败显式报错**：报告头包含 `run_id`、`host`、`host_version`、`target_framework`、`assembly` 及 `candidate`（SHA-256/bytes/mtime）；写入失败时抛出异常并在命令行明确报告“自检失败”，不再吞错。
- **验证覆盖**：本机已完成 **AutoCAD 2018 / 2024（`net48`）** 与 **AutoCAD 2025 / 2026（`net8.0-windows`）** 四版本 `accoreconsole.exe` 全量自检与负对照，以及双 TFM 1,755 项单元测试；BricsCAD 27 源码条件编译保持兼容，但因本机未安装 BricsCAD 27 SDK 未做二进制实测。
