<div align="center">

<img src="docs/assets/gbtools-banner.svg" alt="GBTools 国标标注模板" width="100%" />

<h3>一款纯离线、零代理实体的 AutoCAD 制图标准化插件与院标生态工具</h3>

<p>
  <a href="https://github.com/moshouhot/GBTools/releases/tag/v1.5.0"><img src="https://img.shields.io/badge/Release-v1.5.0-0ea5e9?style=for-the-badge" alt="Release v1.5.0" /></a>
  <img src="https://img.shields.io/badge/AutoCAD-2015--2026-1d4ed8?style=for-the-badge" alt="AutoCAD 2015-2026" />
  <img src="https://img.shields.io/badge/.NET-4.8%20%7C%208.0-6366f1?style=for-the-badge" alt=".NET 4.8 and 8.0" />
  <img src="https://img.shields.io/badge/DWG-100%25%20原生对象%20·%20零代理实体-10b981?style=for-the-badge" alt="100% Native CAD Objects" />
  <img src="https://img.shields.io/badge/Tests-5902%20Passed-059669?style=for-the-badge" alt="Tests Passed" />
</p>

<p>
  <a href="#-30-秒极速试用"><strong>🚀 30 秒极速试用</strong></a> ·
  <a href="#-为什么选择-gbtools"><strong>✨ 核心亮点</strong></a> ·
  <a href="#-院标规则包与团队部署"><strong>📦 院标体系</strong></a> ·
  <a href="#-常用命令速查"><strong>⌨️ 命令速查</strong></a> ·
  <a href="#-非破坏工程安全承诺"><strong>🛡️ 安全承诺</strong></a> ·
  <a href="#-实机验证与边界说明"><strong>✅ 验证状态</strong></a> ·
  <a href="CHANGELOG.md"><strong>📝 更新日志</strong></a>
</p>

</div>

---

## 🎯 为什么选择 GBTools？

很多 CAD 标准化插件要么太重（写代理实体、对方电脑打不开、强制联网/注册），要么太旧（不支持 AutoCAD 2025/2026 .NET 8，或动不动覆盖老图的样式与图层）。**GBTools** 从工程一线痛点出发：

| 常见画图痛点 | GBTools 的解决方式 |
|---|---|
| 换专业/换图幅就要手调字高、箭头、标题栏？ | 内置 **30 个工程行业 × 15 种图幅（含 10 种加长幅面）× 150 套标注样式**，一键生成 |
| 先画完图再配图框，反复试比例太麻烦？ | **`GBTBOXFIT` 框选智能套框**：框选图形自动避开标题栏，推荐最合适的图幅、方向与比例 |
| 同事图纸标注五花八门，想统一又怕把老图洗坏？ | **`GBTRESTYLE` / `GBTRESTYLEALL` 非破坏洗图**：只改标注，不覆写同名自定义样式，锁层自动跳过 |
| 每个设计院都有自己的图层、字体、老图框？ | 配套独立 **`GBTools院标管理器.exe`**：用 Excel 或直接从标准 DWG 抽取生成 `.gbtpack`，一键分发全院 |
| 担心插件绑架图纸、升级版本就报错？ | **纯离线、100% 原生 CAD 对象**（零 Proxy 实体），支持 AutoCAD **2015–2026**，安装器一键干净卸载恢复 |

---

## 🚀 30 秒极速试用

### 第一步：下载发布包（任选其一，国内推荐 Gitee）

- **Gitee Release（国内高速下载）**：[前往 Gitee 下载 `GBTools-v1.5.0-AutoCAD2015-2026.zip`](https://gitee.com/ilangel/GBTools/releases/tag/v1.5.0)
- **GitHub Release**：[前往 GitHub 下载 `GBTools-v1.5.0-AutoCAD2015-2026.zip`](https://github.com/moshouhot/GBTools/releases/tag/v1.5.0)

解压后请把整个文件夹放到固定位置（例如 `D:\Tools\GBTools`），包内恰好 4 个干净文件，**零多余依赖**：

```text
GBTools-v1.5.0\
├── GBTools安装器.exe                         # 双击安装/卸载 AutoCAD 2015–2026（支持 --pack 绑定院标）
├── GBTools院标管理器.exe                     # 独立院标制作工具（Excel/DWG 抽取、校验与 .gbtpack 打包）
├── net48\GbtTemplates.AutoCAD.dll            # AutoCAD 2015–2024 插件（v1.5.0.0）
└── net8.0-windows\GbtTemplates.AutoCAD.dll   # AutoCAD 2025–2026 插件（v1.5.0.0）
```

### 第二步：双击安装（免管理员权限，可完整撤销）

1. 双击 **`GBTools安装器.exe`**，程序会自动列出本机已安装的 AutoCAD 2015–2026 实例；
2. 勾选需要启用的 AutoCAD 版本，点击 **“安装或更新所选”**（仅在当前用户 `HKCU` 写入按需加载项，不改系统目录、不复制 DLL）；
3. 若想临时体验不想写注册表，也可直接在 CAD 里输入 `NETLOAD` 手动加载对应版本 DLL。

### 第三步：打开 AutoCAD 马上体验

- 顶部自动出现原生 **「国标工具」Ribbon 选项卡**，点击 **「国标面板」** 或命令行输入 `GBTPANEL` 呼出可停靠现代侧边栏（自动跟随 AutoCAD 暗/亮主题）；
- 习惯经典弹窗的用户，随时输入 `GBT` 打开经典主窗口，或用 `GBTBOXFIT` 框选现有图形体验自动套框！

---

## ✨ 核心功能一览

### 1. 现代化交互体验（原生 Ribbon + WPF 侧边栏 + 经典窗口并存）
- **AutoCAD 原生「国标工具」Ribbon 选项卡**（`GBTRIBBON`）：4 大高频分组（起图与图框 / 标注与图层 / 符号与企业资源 / 标准包与工具），纯代码矢量图标，幂等挂载并在切换工作空间（`WSCURRENT`）后自动恢复。
- **可停靠 WPF 侧边栏**（`GBTPANEL`）：自动响应 AutoCAD `COLORTHEME` 暗/亮主题切换；内置 **34 个符号、企业图框/符号缩略图、当前专业图层**即时搜索与一键操作；所有按钮通过文档绑定单次队列安全投递 CAD 命令，绝不跨文档串台。
- **完全向后兼容**：完整保留经典 `GBT` WinForms 主窗口与全部既有命令行；在 `accoreconsole.exe` 无界面控制台环境下自动安全降级零崩溃。

### 2. 30 行业国标图框、智能套框与 34 个原生符号
- **30 个覆盖全专业的行业目录**：机械、建筑、结构、土木、给排水、暖通空调、电气、消防、市政道路、桥梁、隧道、轨道交通、水利水电、岩土勘察、测绘、通信、自控仪表、电力、化工、工艺管道、石油天然气、压力容器、钢结构、冶金、矿山、环境工程、园林景观、室内装饰、装配式、通用。
- **15 种图幅 & 布局纸空间**：基本幅面 A4–A0 + **10 种 GB/T 14689 加长幅面**；模型空间按 `1:N` 缩放，布局纸空间按 `1:1` 绘制并可选创建 `1:N` 比例视口；新图框携带 `GBTOOLS` XData 标记。
- **双版式标题栏**：12 栏工程通用版 + GB/T 10609.1 四区风格版（按行业自动匹配签字角色，比例自动派生），不兼容旧块自动 `_v3_1` 安全退避。
- **34 个常用原生符号**：其中 **17 个为 `_v3` 带属性块**（索引、标高、轴号、设备/仪表位号、管口、控制点、桩位等），支持**连续插入与编号自动递增**。
- **双轨中文字体 & 专业图层**：支持 **TTF（默认仿宋）** 与 **SHX + 中文大字体** 非破坏共存与本机回退；`GBTLAYERS` 只补建缺失图层，不动已有层与当前层；默认严格保持 `DIMTIH=1` / `DIMTOH=1` 水平文字习惯，按需勾选切换沿尺寸线排列（`0/0`）。

---

## 📦 院标规则包与团队部署

<p align="center">
  <img src="docs/assets/gbtools-architecture.svg" alt="GBTools v1.5.0 架构与工作流示意图" width="100%" />
</p>

- **内置默认包 `builtin-gb`**：开箱即用，无需任何配置。
- **独立院标管理器（`GBTools院标管理器.exe`）**：零 Office、零 CAD 依赖；支持 `.xlsx` 图层/样式/专业表双向导入导出，也可配合插件 `GBTEXPORTPACK` 从公司现有标准 DWG 只读反向抽取规范，一键编译为发布目录或 `.gbtpack` 单文件归档。详见 [tools/README.md](tools/README.md)。
- **三层属性映射与老图框挂载**：`GBTMAP` 点选公司老图框即可建立映射；`GBTRESOURCE` 经 SHA-256 与 Proxy 校验后安全插入企业 DWG 图框/符号（支持预生成缩略图）。
- **全院静默分发**：`GBTools安装器.exe` 支持 GUI 或命令行 `--pack <目录|UNC共享|.gbtpack>` 事务性绑定企业标准包；插件端通过 `GBTPACK` / `GBTPACKSYNC` 支持内网 UNC 目录增量异步同步与离线缓存。详见 [installer/README.md](installer/README.md)。
- **规则包驱动非破坏洗图（`GBTRESTYLE` / `GBTRESTYLEALL`）**：外部院标包严格应用包内标注预设、字体与 `DIMLFAC=1.0` 全字段校验；遇到同名自定义样式绝不覆写，自动确定性退避并跨次幂等复用；绝不盲猜未知企业层名。

---

## ⌨️ 常用命令速查

| 分类 | 命令 | 说明 |
|---|---|---|
| **现代界面** | `GBTPANEL` / `GBTRIBBON` | 打开 WPF 可停靠侧边栏 / 挂载或恢复原生「国标工具」Ribbon 选项卡 |
| **经典窗口** | `GBT` / `GBTFRAME` / `GBTDIM` / `GBTSYM` / `GBTPRO` | 打开经典主窗口（直接定位对应功能页） |
| **高频出图** | `GBTQ` / `GBTBOXFIT`（`GBTFRAMEFIT`） | 快速按上次设置套框+标注 / 框选图形智能推荐图幅与比例并套框（模型空间） |
| **样式与图层** | `GBTBUILD` / `GBTLAYERS` | 补建全部缺失标注样式（不覆盖自定义） / 补建当前专业缺失图层 |
| **院标洗图** | `GBTRESTYLE` / `GBTRESTYLEALL` | 按当前院标非破坏更新所选（支持 pickfirst）或全图布局中的标注 |
| **院标与资源** | `GBTPACK` / `GBTPACKSYNC` / `GBTMAP` / `GBTRESOURCE` / `GBTEXPORTPACK` | 切换/同步标准包、点选老图框建映射、插企业 DWG 资源、只读抽取标准图快照 |
| **自检与帮助** | `GBTSELFTEST` / `GBTHELP` | 空白图跨版本全量自检（第 0–12 节） / 打印命令行速查 |

---

## 🛡️ 非破坏工程安全承诺

1. **100% 原生 CAD 对象**：所有图框、标题栏、符号、标注样式、图层均为原生实体与块定义，**零 Proxy Entity**，发给任何没装插件的甲方/审图单位都能原样打开编辑。
2. **绝不覆写已有自定义**：已有同名图框块、符号块、文字样式、标注样式、图层绝不静默覆盖，自动安全退避或只读保留。
3. **默认保持 `DIMTIH=1` / `DIMTOH=1`**：不擅自改变老用户与历史图纸的标注文字方向习惯；首次使用无记录时 `GBTQ`/`GBTRESTYLE` 明确拒绝，不用出厂默认值悄悄改图。
4. **零目标零写入 & 锁层保护**：没有可修改标注时绝不创建任何样式或图层；锁定/冻结图层及普通块定义内的对象受保护不被误改；事务失败完整回滚。
5. **纯离线 & 零运行期依赖**：不联网、不在线下字体、不依赖 Office；插件输出目录严格核验零 Autodesk 宿主 DLL 泄漏。
6. **可回滚安装与卸载**：安装器仅写当前用户 HKCU，首次安装完整备份原键值，检测到外部修改或用户新增文件时拒绝覆写/误删。

---

## 📖 详细技术参考（点击展开）

<details>
<summary><strong>1. 30 个行业标题栏 12 栏映射与版式说明</strong></summary>

- **工程通用版**：12 个原生属性（Tag `F01…F12`，Prompt 为行业中文栏目名），块名 `GBT_TB_<行业代码>_<图幅>_T<字高×10>_GEN_v3`。
- **GB 四区版**：按 GB/T 10609.1 的更改区、签字区、其他区、名称及代号区整理的 180×56 mm 10 属性版式，按行业自动匹配签字角色（如建筑用“审定”，测绘用“测量/绘图/检查/审定”），比例栏自动派生。

| 行业 | 12 个栏目（可在窗口逐行编辑） |
|---|---|
| 机械 | 工程名称、图样名称、图样代号、材料标记、比例、图幅、设计、校对、审核、批准、日期、单位名称 |
| 通用 | 工程名称、图名、图号、比例、图幅、版次、设计、校对、审核、批准、日期、单位名称 |
| 化工 | 项目名称、装置/车间、图名、图号、设备名称、规格/型号、设计、校核、审核、审定、日期、设计单位 |
| 给排水、暖通空调 | 工程名称、子项名称、图名、图号、系统/专业、比例、设计、校对、审核、审定、日期、设计单位 |
| 消防 | 工程名称、子项名称、图名、图号、系统、比例、设计、校对、审核、审定、日期、设计单位 |
| 市政道路、桥梁、隧道 | 工程名称、道路/桥梁/隧道名称、图名、图号、专业、比例、设计、校对、审核、审定、日期、设计单位 |
| 岩土勘察 | 工程名称、勘察阶段、图名、图号、专业、比例、设计、校核、审核、审定、日期、勘察单位 |
| 测绘 | 工程名称、测区名称、图名、图号、专业、比例、测量、绘图、检查、审定、日期、测绘单位 |
| 工艺管道 | 工程名称、装置/工段、图名、图号、管道号、比例、设计、校核、审核、审定、日期、设计单位 |
| 石油天然气 | 项目名称、装置/站场、图名、图号、专业、比例、设计、校核、审核、审定、日期、设计单位 |
| 压力容器 | 产品名称、设备位号、图样名称、图样代号、材料标记、比例、设计、校核、审核、批准、日期、制造单位 |
| 矿山 | 矿山名称、子项名称、图名、图号、专业、比例、设计、校核、审核、审定、日期、设计单位 |
| 冶金 | 项目名称、车间/工段、图名、图号、专业、比例、设计、校核、审核、审定、日期、设计单位 |
| 环境工程 | 项目名称、装置/车间、图名、图号、专业、比例、设计、校核、审核、审定、日期、设计单位 |
| 室内装饰 | 工程名称、空间名称、图名、图号、专业、比例、设计、绘图、审核、审定、日期、设计单位 |
| 土木、建筑、结构、电气、轨道交通、水利水电、通信、电力、钢结构、园林景观、装配式 | 工程名称、子项名称、图名、图号、专业、比例（建筑/电力为阶段）、设计、校对、审核、审定、日期、设计单位 |
| 自控仪表 | 工程名称、装置/车间、图名、图号、专业、比例、设计、校对、审核、审定、日期、设计单位 |

> 标准依据：参考 GB/T 14689 图幅、GB/T 10609.1 标题栏、GB/T 4458.4 尺寸注法与常用制图习惯预置；各院若有差异请用界面或 `GBTools院标管理器.exe` 自定义，本工具不宣称取得正式标准认证。

</details>

<details>
<summary><strong>2. 34 个内置常用符号清单（含 17 个 _v3 属性自增符号）</strong></summary>

| 分类 | 符号 |
|---|---|
| 通用 | 索引符号、标高符号、剖切符号、折断线、中心线符号 |
| 机械 | 基准符号 A、表面粗糙度 Ra 3.2、形位公差框格、焊缝符号 |
| 土木 / 建筑 | 坐标标注 X / Y、指北针 N、轴号 1 |
| 给排水 / 消防 / 暖通 | 检查井、水泵、消火栓、喷淋头、风口、风机 |
| 化工 / 仪表 / 压力容器 | 设备位号 V-101、物料流向箭头、阀门符号、仪表位号 PI-101、管口 N1 |
| 电气 | 接地符号、灯具符号、单极开关、插座、配电箱 |
| 水利 / 道路 / 园林 / 测绘 / 岩土 | 水位符号、坡度符号、乔木符号、灌木符号、测量控制点 K1、桩位 1 |

</details>

<details>
<summary><strong>3. 标注样式、中文字体、图层与状态文件位置</strong></summary>

- **标注样式**：`GBT-行业-图幅`（`DIMSCALE=N`，A4–A0 基础字高 2.5–4.0 mm 按行业系数 0.95/1.0/1.05 调节；建筑/结构等 15 个专业默认 45° 斜线 `DIMTSZ=0.7×字高`，其余默认实心箭头；`DIMZIN` 默认 8 抑制尾零，可取消勾选改 0 保留尾零；默认 `DIMTIH=1`/`DIMTOH=1`）。
- **中文字体**：TTF 默认仿宋 `simfang.ttf`（`GBT-仿宋`），SHX 默认 `simplex.shx` + `gbcbig.shx`（`GBT-中文-SHX`）；只在本机字体与支持路径中查找与回退，不在线下载。
- **专业基础图层**：每行业 8 个通用层（含不打印的 `GBT-构造线`）+ 代表专业 2 个行业增量层；缺线型回退 `Continuous` 并说明。
- **用户数据目录（不随包发布）**：
  - `%AppData%\GBTools\settings.json`（状态 v3，分离草稿与已套用图框/标注）、`profiles.json`、`GBTools.log`、`selftest.txt`
  - `%LocalAppData%\GBTools\packs\`（院标包版本缓存）、`%LocalAppData%\GBToolsInstaller\state.json`（安装器回执）

</details>

<details>
<summary><strong>4. 从源码构建、测试与统一打包（开发者）</strong></summary>

需要 **.NET 8 SDK** 与 **.NET Framework 4.8 Targeting Pack**（Windows PowerShell 5.1）：

```powershell
# 1. 构建 AutoCAD 双目标插件（net48 + net8.0-windows）并运行双目标单测
.\scripts\build-all.ps1 -Configuration Release

# 2. 一键构建统一 v1.5.0 四文件目录（artifacts\v1.5.0\）+ 双重黑盒校验 + 四宿主实机自检
.\scripts\build-v15-release.ps1 -Configuration Release

# 3. 单独运行安装器与院标管理器单测
dotnet test .\installer\tests\GBToolsInstaller.Tests.csproj -c Release -p:Platform=x64
dotnet test .\tools\tests\GBToolsPackStudio.Tests.csproj -c Release

# 4. 可选：构建 BricsCAD 27（需本机安装 BricsCAD 27 SDK）
.\scripts\build-all.ps1 -IncludeBricsCAD
```

| 宿主 | 目标框架 | 插件产物路径 |
|---|---|---|
| AutoCAD 2015–2024 | `net48` | `src\GbtTemplates\bin\AutoCAD\net48\GbtTemplates.AutoCAD.dll` |
| AutoCAD 2025–2026 | `net8.0-windows` | `src\GbtTemplates\bin\AutoCAD\net8.0-windows\GbtTemplates.AutoCAD.dll` |
| BricsCAD 27（共享源码） | `net8.0-windows` | `src\GbtTemplates\bin\BricsCAD\GbtTemplates.dll` |

</details>

<details>
<summary><strong>5. 跨版本自检 GBTSELFTEST（第 0–12 节）覆盖项</strong></summary>

请在新建的**空白图纸**中运行 `GBTSELFTEST`（首次写入前先只读检查空白图护卫，含已有实体或 `GBT-*` 样式/块/图层时零写入直接拒绝；支持进程级环境变量 `GBT_SELFTEST_REPORT_PATH` 指定独立报告路径）：

0. 零标注 `GBTRESTYLEALL` 零写入核验；
1. 150 套标注样式与 `DIMZIN` 8↔0 往返；
2. `GBTBUILD` 保留自定义样式、不改当前样式；
3. 150 种图框组合隔离侧库提交回读 + 加长幅面、框选套框、`GBTOOLS` XData、布局纸空间 1:1/视口、回滚与另存重读；
4. 34 符号块与 17 个 `_v3` 属性自增、不兼容 `_v3_1` 退避；
5. `GBTRESTYLE` pickfirst / 锁层跳过 / 非标注忽略 与 `GBTRESTYLEALL`；
6. 标注文字方向 `1/1 ↔ 0/0` 往返与 `GBTBUILD` 基线；
7. TTF / SHX 双轨共存、同名保护退避与缺字回退；
8. 专业基础图层逐项回读、自定义层保护、缺线型回退与事务回滚；
9. 标准包运行时（`builtin-gb` 与外部包 `UsePackScope`）；
10. 三层属性映射与外部 DWG 资源校验/插入；
11. `GBTEXPORTPACK` 只读标准图抽取（源库零修改）；
12. **现代 UI 无头隔离与院标洗图（`12A`–`12H`，33 项断言）**：无头命令安全降级、`COLORTHEME` 映射、外部包标注参数/字体/图层洗图、`DIMLFAC=1000` 同名样式冲突退避（保留原样式与 `db.Dimstyle`）、普通块隔离、重复幂等与异常回滚。

</details>

---

## ✅ 实机验证与边界说明

### v1.5.0 自动化与四版本实机验证结果（2026-12-23）

以下四版本实机结果均由 `scripts\build-v15-release.ps1` 构建并直接从最终交付目录 `artifacts\v1.5.0\` 加载 `1.5.0.0` DLL 串行运行 `scripts\test-v15-hosts.ps1` 获得：

| AutoCAD 宿主 | 架构 / 框架 | Section 12 断言 | 报告总行数 | 实机 `run_id` | 结论 |
|---|---|---:|---:|---|---|
| **AutoCAD 2018**（`22.0s`） | `net48` | `33 / 33 PASS` | 322 | `9a60be53f24f44549a31dcef8ea8c542` | **PASS**（`failures=0`） |
| **AutoCAD 2024**（`24.3`） | `net48` | `33 / 33 PASS` | 320 | `f73f5e0ccd9745c8b8af1b7029770eed` | **PASS**（`failures=0`，1 条已知控制台视口 `NOTE`） |
| **AutoCAD 2025**（`25.0`） | `net8.0-windows` | `33 / 33 PASS` | 322 | `1f49f6b95ae146d6bbc4d4edc03d4309` | **PASS**（`failures=0`） |
| **AutoCAD 2026**（`25.1`） | `net8.0-windows` | `33 / 33 PASS` | 322 | `113b3cadaee3404f942f15cdc0e67d0c` | **PASS**（`failures=0`） |

- **单元测试**：插件与 WPF STA 双目标单测 **`2,758 × 2` PASS** + 院标管理器 **`240 / 240` PASS** + 安装器 **`146 / 146` PASS**（合计 **5,902 项全绿**）。
- **交付黑盒验证**：`installer\tests\check-delivery.ps1` **17 / 17 PASS**（含 `1.5.0.0` 版本校验与 `--pack` 端到端）、`tools\tests\check-studio.ps1` **PASS**。

### 如实披露的未测边界

- **BricsCAD 27 二进制未在宿主机实测**：本机未安装 BricsCAD 27 SDK；源码严格维持 `#if AUTOCAD` / `#else` 条件编译兼容，但建议在有 BricsCAD 27 的环境使用 `-IncludeBricsCAD` 构建并运行 `GBTSELFTEST` 后再用于生产。
- **桌面交互式 UI 抽检**：上述四版本实机自动化运行于无界面 `accoreconsole.exe`，完整桌面 AutoCAD 中点击 Ribbon 选项卡、WPF `PaletteSet` 停靠/自动隐藏/实时 `COLORTHEME` 切换与高 DPI 视觉效果欢迎在交互式桌面环境中体验并反馈。
- AutoCAD 2015–2017、2019–2023 共用同一 `net48` 产物，未逐年实测；本说明不做跨机器耗时承诺。

---

## 🗺️ 路线图与反馈

- 完整演进规划（v1.4 → v1.5 → v2.0 跨 DWG 批量标题栏与出图规范体检）见 [docs/ROADMAP-v1.4-v2.0.md](docs/ROADMAP-v1.4-v2.0.md)。
- 欢迎在 **Issues** 中反馈你常用的 AutoCAD 版本、行业模板需求或桌面端高 DPI 显示细节！
