# GBTools 国标标注模板安装器（v1.5）

`GBTools安装器.exe` 为 AutoCAD 2015–2026 的每个实例登记 GBTools 插件的按需加载注册项（当前用户 HKCU）。安装器本身**不复制、不删除**插件 DLL：它登记的是与安装器同目录下的外置 DLL 路径。

## 交付目录结构

```
GBTools安装器.exe
net48\GbtTemplates.AutoCAD.dll            AutoCAD 2015–2024（R20.0–R24.3，.NET Framework 4.8）
net8.0-windows\GbtTemplates.AutoCAD.dll   AutoCAD 2025–2026（R25.0–R25.1，.NET 8）
```

v1.5.0 统一本地交付目录为 `artifacts\v1.5.0\`（由 `scripts\build-v15-release.ps1` 生成，包含 `GBTools安装器.exe`、`GBTools院标管理器.exe` 及两份 `1.5.0.0` 插件 DLL）；单独运行 `scripts\build-installer.ps1` 时仍严格按上述 3 文件契约暂存与验收。安装器本身不硬编码插件版本：界面与 `info` 显示的“源插件版本”读取自同目录下的 DLL。

上述核心文件不含 `.pdb`、`.config`，也不含任何 Autodesk 宿主程序集（acmgd、acdbmgd、accoremgd、acmgdinternal、AdWindows、AcWindows、AcTcMgd、AcCui）。请把整个目录放到固定位置后再安装；移动目录后需要重新执行“安装或更新”。

## 图形界面

双击 `GBTools安装器.exe`（不带参数）即可打开中文界面：

- 列表显示发现的全部 AutoCAD 实例：CAD 版本、产品及语言、目标框架、源插件版本、当前状态（未安装 / 已安装 / 可更新 / 注册冲突 / 外部已修改 / 加载文件无效 / 尚未初始化 / 残留注册）。
- 默认**不勾选**任何实例；勾选后点击“安装或更新所选”或“卸载所选”。每次操作前都会弹窗确认。
- 若目标实例已有非本安装器写入的 `Applications\GBTools`（注册冲突或外部已修改），会列出实例 ID、当前 LOADER 与新的 DLL 路径，只有明确选择“是”才会替换。
- “尚未初始化”表示该 AutoCAD 还没有为当前 Windows 用户启动过：请先正常启动并退出一次 AutoCAD，再点击“刷新实例”。
- 操作完成后请重启对应的 AutoCAD 实例使其生效。
- 实例列表下方的“院标包（可选）”可填写路径，或用“选择目录”“选择文件”（`.gbtpack`）选取，“清除”即不绑定；下方显示当前受管绑定。见[院标包](#院标包--pack)。

`GBTools安装器.exe --demo-dir <目录>` 以隔离演示模式打开界面（使用 `<目录>\registry.json`，完全不访问 Windows 注册表）。

## 命令行

命令行输出均为单个 UTF-8 JSON 对象（`--help`/`--version` 除外）。退出码：0 成功，1 操作失败，2 参数错误，130 已取消。

```
GBTools安装器.exe info                                 检查同目录下的插件 DLL（不访问注册表）
GBTools安装器.exe list                                 列出实例、插件与安装回执状态（status 同义）
GBTools安装器.exe install <实例ID>... [--replace]      预览安装（只读）
GBTools安装器.exe install <实例ID>... --apply          执行安装或更新
GBTools安装器.exe install <实例ID>... --pack <路径> [--apply]   安装并绑定院标包
GBTools安装器.exe uninstall <实例ID>... [--apply]      预览 / 执行卸载
GBTools安装器.exe recover [--apply]                    预览 / 恢复未完成的事务
GBTools安装器.exe --demo-dir <目录> demo-init           创建隔离演示注册表
```

实例 ID 形如 `R24.3/ACAD-7101:804`（见 `list` 输出）。不带 `--apply` 时所有命令都只预览，不做任何修改；`install`/`uninstall` 必须显式列出实例 ID，从不默认作用于全部实例。任何命令前都可加 `--demo-dir <目录>` 改用隔离演示环境。

## 院标包（`--pack`）

`--pack <路径>` 只用于 `install`（其他命令使用时以退出码 2 拒绝），路径可以是：

- 本地发布目录：直接绑定该目录，之后需保持可访问；
- UNC 共享目录（`\\服务器\共享\...`）：同上；
- `.gbtpack` 归档文件：解包到 `%LOCALAPPDATA%\GBTools\pack-sources` 后绑定解包副本，原文件之后可以删除。

```
GBTools安装器.exe install R24.3/ACAD-7101:804 --pack D:\packs\acme.gbtpack            预览
GBTools安装器.exe install R24.3/ACAD-7101:804 --pack D:\packs\acme.gbtpack --apply    执行
```

- 绑定按 Windows 用户生效：当前用户的所有受管 CAD 实例共用同一标准包；卸载最后一个受管实例时恢复绑定前的选择。
- 院标包不可用时（预览 `canApply=false`）整个安装不执行。不带 `--pack` 时不改动已有绑定，行为与 v1.4 相同。
- `install`/`uninstall`/`recover` 涉及院标包时 JSON 多一个 `pack` 对象；`list` 在存在受管绑定时多一个 `packBinding` 对象。
- `--demo-dir` 模式下缓存与归档副本位于 `<目录>\GBTools\packs`、`<目录>\GBTools\pack-sources`，不读写真实用户缓存。

## 注册约定（AutoCAD 2015–2026）

每个实例只写入一个键：

```
HKCU\Software\Autodesk\AutoCAD\<R版本>\<产品键>\Applications\GBTools
    DESCRIPTION  REG_SZ     GBTools 国标标注模板
    LOADER       REG_SZ     <交付目录>\net48\GbtTemplates.AutoCAD.dll（或 net8.0-windows\...）
    LOADCTRLS    REG_DWORD  2     （启动时加载）
    MANAGED      REG_DWORD  1
```

- 只写 HKCU，从不写 HKLM；不修改 `SECURELOAD`、`TRUSTEDPATHS`，也不关闭正在运行的 AutoCAD。
- 卸载只删除（或恢复）`Applications\GBTools`，不会删除 `Applications` 父键、插件 DLL 或 `%AppData%\GBTools\` 下的用户数据。

## 备份与恢复保证

- 安装状态与回执保存在 `%LOCALAPPDATA%\GBToolsInstaller\state.json`（演示模式下在演示目录中），写入均为原子替换。
- 首次安装前会完整备份原有 `Applications\GBTools` 子树（全部值类型及子键）；卸载时按备份完整恢复原有的值与子键，原本不存在则删除。
- 每次写操作前先写 `pending.json`；任一步失败会立即回滚。若进程中断，下次启动时界面顶部会出现黄色提示条，安装/卸载被阻止，需先“恢复未完成操作”（命令行：`recover --apply`）。
- 检测到外部修改（注册项在安装后被其他程序改动）时，安装（即使使用 `--replace`）、卸载和自动恢复都会拒绝执行并保留现场，不覆盖他人的修改；`--replace` 只适用于没有安装回执的冲突注册项。自动恢复同样会拒绝外部删除（事务前后都存在的值或子项在当前注册表中缺失）。`--demo-dir` 的值为空、含非法字符或指向已有文件时直接以退出码 2 拒绝，绝不回退到真实注册表。
- 状态文件损坏时安装器拒绝继续，绝不把损坏文件当成空状态。

## 构建与验证

在仓库根目录执行（Windows PowerShell 5.1）：

```powershell
# 构建插件与安装器，生成 artifacts\v1.4.0\ 交付目录（仅在所有检查通过后才替换输出目录）
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
# 可选参数：-Configuration Release  -OutputDir artifacts\v1.4.0  -SkipPluginBuild  -ExpectedPluginVersion 1.4.0.0

# 单元与界面冒烟测试（隔离临时目录，不访问真实注册表）
dotnet test installer\tests\GBToolsInstaller.Tests.csproj -p:Platform=x64

# 交付黑盒检查（全部使用 --demo-dir，绝不写真实注册表）
powershell -ExecutionPolicy Bypass -File installer\tests\check-delivery.ps1 -ExePath "artifacts\v1.4.0\GBTools安装器.exe"
# 可选参数：-ExpectedPluginVersion 1.4.0.0
```

**插件版本核验**：`-ExpectedPluginVersion` 缺省时取 `src\GbtTemplates\GbtTemplates.csproj` 的 `<AssemblyVersion>`（当前 `1.5.0.0`）。

`check-delivery.ps1` 的 `I18`（`--pack`）用例需要 v1.5.0 构建，而脚本默认 `-ExePath` 仍指向 `artifacts\v1.4.0\`，请显式指定：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -OutputDir artifacts\v1.5.0-installer -ExpectedPluginVersion 1.5.0.0
powershell -ExecutionPolicy Bypass -File installer\tests\check-delivery.ps1 -ExePath "artifacts\v1.5.0-installer\GBTools安装器.exe" -ExpectedPluginVersion 1.5.0.0
```

- `build-installer.ps1` 在替换输出目录**之前**检查两份暂存 DLL 的 `AssemblyName.Version` 与 `FileVersion`，并要求安装器 `info` 对两个目标框架报告的 `version` 均等于期望版本；任一不符即失败，原输出目录保持不变。
- `check-delivery.ps1` 的 `V01` 用例对交付目录中的两份 DLL 做同样的 `AssemblyVersion` / `FileVersion` / `info` 版本核验。

交付检查全部通过时输出 `DELIVERY CHECK PASS (N/N)` 并以 0 退出，否则列出失败用例并以 1 退出。
