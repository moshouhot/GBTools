# GBTools 院标管理器（v1.5.0）

单个 `GBTools院标管理器.exe`（.NET Framework 4.8，x64），用于编辑、校验和打包院标规则包。不依赖 Office，也不需要加载 CAD DLL。

- 不带参数启动：图形界面。
- 带任意参数启动：命令行模式，输出英文 JSON。

所有操作都不覆盖已有的输出。

## 图形界面流程

1. **院标项目**：选择项目目录后“加载项目”，或“新建项目”（目录须不存在或为空）。可编辑 ID、名称、版本、最低插件版本、默认专业。修改后须“保存元数据”才能打包。
2. **图层与样式 (Excel)**：导出 Excel 模板，编辑后用“导入 Excel”生成新项目目录，当前项目不被修改。各工作表行数在导入完成后显示。
3. **图框与 DWG 抽取**：选择快照目录并“扫描 DWG 快照”，按需指定文字样式、标注样式和目标专业（留空表示公共图层），再“导入 DWG 快照”生成新项目目录。本页同时列出当前项目的资源文件。
4. **校验与发布**：填写发布目录和/或 `.gbtpack` 归档路径（至少一项），“仅校验”或“校验并打包”。问题显示在诊断表中。

第 2、3 步导入后，请回到第 1 步加载新项目，再发布。

## 命令行

```text
GBTools院标管理器.exe --new-project --id <id> --name <name> --out <dir>
GBTools院标管理器.exe --validate <project-or-release-or-gbtpack>
GBTools院标管理器.exe --export-xlsx <project> --out <file.xlsx>
GBTools院标管理器.exe --import-xlsx <file.xlsx> --project <project> --out <new-dir>
GBTools院标管理器.exe --inspect-dwg <snapshot-dir>
GBTools院标管理器.exe --import-dwg <snapshot-dir> --project <project> --out <new-dir> [--text-style <name>] [--dim-style <name>] [--discipline <name>]
GBTools院标管理器.exe --build-pack <project> [--out <release-dir>] [--archive <file.gbtpack>]
GBTools院标管理器.exe --version
GBTools院标管理器.exe --help
```

- 命令必须是第一个参数；选项值不能以 `-` 开头。
- `--build-pack` 的 `--out` 与 `--archive` 至少给一个。
- `--new-project` 使用版本 `1.0.0`、最低插件版本 `1.5.0`、默认专业“建筑”，需要时在界面或 `project.json` 中修改。
- 除 `--help`（纯文本，`-h`、`/?` 同）外，每条命令向标准输出写一个 UTF-8（无 BOM）JSON 对象。

| 退出码 | 含义 |
| --- | --- |
| 0 | 成功 |
| 1 | 操作失败（原因见 JSON 中的诊断） |
| 2 | 参数错误 |
| 130 | 已取消（Ctrl+C） |

本程序是窗口子系统 exe，交互式控制台默认不等待它结束。脚本中请等待进程并读取退出码，例如：

```powershell
$p = Start-Process -FilePath '.\GBTools院标管理器.exe' -ArgumentList '--validate', 'D:\packs\demo' -Wait -PassThru -NoNewWindow -RedirectStandardOutput result.json
$p.ExitCode
```

## Excel 结构（`.xlsx`）

固定三个工作表，第 1 行是表头，表名和列名须完全一致。不接受多余的列、公式和错误值；文本列请设为“文本”格式。

**`layers`**：图层

| 列 | 取值 |
| --- | --- |
| `discipline` | 专业名；留空为公共图层（至少一行） |
| `name` | 图层名 |
| `aci` | 整数 1–255 |
| `linetype` | `Continuous`、`CENTER`、`DASHED` |
| `lineWeightHundredthsMm` | 标准线宽（0.01 mm）：0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211 |
| `isPlottable` | `TRUE` / `FALSE` |

**`styles`**：文字与标注样式（有且仅有一行数据）

- `fontMode`（`TTF` 或 `SHX`）、`ttfFontFile`、`shxFontFile`、`bigFontFile`（可空）。字体只写文件名，不带路径。
- `textHeightScale`、`arrowScale`、`dimexeScale`、`dimexoScale`、`dimgapScale`、`tickScale`：(0, 10]，留空表示不设置。
- `decimals`：0–4，可空；`alignDimTextWithDimensionLine`：留空或 `FALSE`。

**`disciplines`**：专业

- `name`、`code`、`field01` … `field12`、`decimals`（0–4）、`textFactor`（(0, 10]）、`useSlashTicks`。
- `papers`、`framePapers`、`recommendedScales`：可空，填 JSON 数组文本。

导入时，`project.json`、`titleblocks.json`、`checks.json` 以及 `frames/`、`symbols/`、`thumbnails/` 从基础项目原样复制。

## 从现有图纸抽取（`GBTEXPORTPACK`）

1. 在已装载 GBTools 插件的 AutoCAD 或 BricsCAD 中打开标准图纸，执行 `GBTEXPORTPACK`。
2. 输入一个新的或空的输出目录（路径可带引号）。命令生成 `standard-dwg.json` 和 `extraction-report.json`，不修改、不保存图纸。
3. 在管理器中扫描该目录，再导入到新项目（或用 `--inspect-dwg`、`--import-dwg`）。

导入规则：

- 有多个可用的文字样式或标注样式时必须明确指定，不会猜选。
- 不指定专业时替换公共图层；指定专业时并入该专业图层组。
- 标注比例按 A3 图幅反算，超出范围的值省略并给出警告。
- 不导入 DIMTIH / DIMTOH，规则包中的标注文字保持水平。
- 无法表达的图层（系统层、外部参照、保留名、重名等）跳过并列出原因。
- 按图块名追加标题栏映射规则，基础项目已有的规则优先。
- 新项目的 `source/` 目录保存快照和 `import-report.json`。

## 构建与交付检查

在仓库根目录执行（需要 .NET SDK）：

```powershell
# 单独构建并校验院标管理器单文件目录
.\scripts\build-studio.ps1 -Configuration Release -OutputDir 'artifacts\v1.5.0-studio'
.\tools\tests\check-studio.ps1 -ExePath 'artifacts\v1.5.0-studio\GBTools院标管理器.exe'
dotnet test tools\tests\GBToolsPackStudio.Tests.csproj -c Release

# 或构建统一 v1.5.0 四文件本地交付目录（artifacts\v1.5.0\）并执行全套黑盒与四宿主实机自检
.\scripts\build-v15-release.ps1 -Configuration Release
```
