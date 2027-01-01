---
name: wpf-screenshots
description: 捕获 Windows WPF 程序窗口/模态对话框截图并用于更新 README、docs 或界面展示图。通过 PrintWindow(PW_RENDERFULLCONTENT) 截图、自动检测并裁剪 Windows 不可见缩放边框、修复圆角纯黑像素，配合 UI Automation 枚举按钮、真实鼠标点击打开模态窗口、MoveWindow 调整物理像素尺寸，并在隔离临时目录运行应用避免污染真实配置。USE FOR：WPF 截图、获取 WPF 窗口/对话框截图、更新 README 截图、界面展示图、PrintWindow 截图黑边、UI Automation 自动点击、窗口缩放截图、DPI 缩放截图、多窗口截图、编写截图脚本。DO NOT USE FOR：网页/浏览器截图（用 Playwright）、非 WPF 跨平台窗口、纯图片压缩或后期修图、与界面无关的纯业务逻辑改动。
argument-hint: '捕获 WPF 窗口截图 / 更新 README 界面截图'
---

# WPF 窗口截图

使用仓库脚本 [scripts/WpfShot.ps1](./scripts/WpfShot.ps1) 在 Windows 桌面上自动操作并捕获 WPF 窗口与模态对话框，生成干净、无黑边、可直接用于 README 的截图。

## 何时使用

- 功能或界面改动后，需要更新 `README.md` / `README.en.md` / `docs/` 中的界面截图
- 需要捕获 WPF 主窗口、设置窗口、模态编辑弹窗等多张截图
- 需要自动化点击 WPF 按钮、调整窗口尺寸后再截图
- 需要解决 PrintWindow 截图黑边、圆角透明区黑块、DPI 缩放导致分辨率/坐标不一致等问题

## 前置条件

- Windows 10/11 交互式桌面会话（非锁屏/无头会话）
- PowerShell 7（`pwsh`，脚本需要 .NET 5+ API 与 UIAutomation 程序集）
- .NET SDK（用于构建最新 WPF 应用）
- 脚本只依赖 `System.Windows.Automation` 与 `System.Drawing`（PowerShell 7 中通过 `Add-Type -AssemblyName` 加载）

## 标准流程

### 1. 明确截图清单

- 对照 `git diff` / 需求确认本次需要展示的最新功能与界面修改（如新增控件、排序按钮、延迟滑块、多选列表、字体变化等）。
- 列出要截取的窗口顺序，例如：主界面 → 亮度曲线设置 → 快捷键设置 → 组合动作编辑 → 亮度动作编辑。

### 2. 构建最新 UI

```powershell
dotnet build src/ScreenManagement.UI/ScreenManagement.UI.csproj -c Debug
```

### 3. 在隔离目录运行（避免污染真实配置）

- `ConfigService` 等桌面应用通常把 `config.json` 放在 `AppContext.BaseDirectory`（exe 所在目录）；把构建输出复制到临时目录并在副本中放演示配置，不修改仓库 `bin/` 或真实用户配置。
- 启动后等待显示器枚举、亮度能力探测等异步初始化完成（ScreenManagement 实测约 5 秒）。

```powershell
$dest = Join-Path $env:TEMP 'sm-shots\app'
if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
New-Item -ItemType Directory $dest -Force | Out-Null
Copy-Item 'src/ScreenManagement.UI/bin/Debug/net10.0-windows10.0.19041.0/*' $dest -Recurse -Force

# 写入演示 config.json（可用本机现有 Debug config.json 改造；DeviceId 需匹配本机显示器）
# 注意：不要在同一会话给 $pid 赋值（PowerShell 只读自动变量），用 $appPid 等名字
$appPid = (Start-Process (Join-Path $dest 'ScreenManagement.exe') -WorkingDirectory $dest -PassThru).Id
$appPid | Set-Content (Join-Path $env:TEMP 'sm-shots\pid.txt')
Start-Sleep -Seconds 5
```

演示配置要点：

- 快捷键示例建议 3 条：一条组合动作（含显示模式 + HDR + 固定亮度/曲线、含延迟与多显示器配置）、一条亮度曲线组合动作、一条独立亮度曲线动作。
- 枚举序列化为字符串（`CompositeAction`、`SetDisplayMode`、`ToggleHdr`、`SetBrightness`、`Extend`、`Fixed`、`Curve` 等）；`ModifierKeys` 是数值位标志（`Alt=1`、`Control=2`、`Shift=4`、`Windows=8`）。
- 曲线预设可放内置 `default-circadian` + 1–2 条自定义曲线（如 `白天办公`、`夜间护眼`），让曲线库列表和画布更直观。
- 窗口尺寸字段（`mainWindowSize` / `hotkeySettingsWindowSize` / `hotkeyEditWindowSize` / `brightnessCurveWindowSize`）设为 `{"width":0,"height":0}` 可让默认尺寸生效；之后每次截图前仍应显式指定尺寸。

### 4. 使用 WpfShot.ps1 操作与截图

**每次调用使用独立的 `pwsh -NoProfile -File` 进程**：避免同一进程已加载的 Add-Type 类型无法更新，并让"点击打开模态窗口"与"后续截图"自然分离。

```powershell
$shot = '.agents/skills/wpf-screenshots/scripts/WpfShot.ps1'
$appPid = [int](Get-Content (Join-Path $env:TEMP 'sm-shots\pid.txt'))

# 4.1 列出该进程的可见顶层窗口（handle / 标题 / 位置尺寸）
pwsh -NoProfile -File $shot -Action ListWindows -ProcessId $appPid

# 4.2 列出指定窗口的按钮（索引 / 名称 / 物理坐标）——先确认按钮顺序再点击
pwsh -NoProfile -File $shot -Action ListButtons -ProcessId $appPid -WindowTitle '快捷键设置'

# 4.3 用真实鼠标点击打开模态窗口（不要对打开模态窗口的按钮使用 UIA InvokePattern）
pwsh -NoProfile -File $shot -Action ClickButton -ProcessId $appPid -WindowTitle 'Screen Management' -ButtonName '亮度曲线' -WaitMs 1800

# 4.4 调整窗口外框物理像素尺寸后截图（自动裁剪黑边/修复圆角）
pwsh -NoProfile -File $shot -Action Capture -ProcessId $appPid -WindowTitle '亮度曲线与节律设置' -OutputPath "$env:TEMP\sm-shots\final\brightness-curve.png" -Width 1209 -Height 1100 -WaitMs 700

# 4.5 点击列表中的第 3 个编辑按钮（同名的 ✎ 按钮按 UI 树顺序用索引区分）
pwsh -NoProfile -File $shot -Action ClickButton -ProcessId $appPid -WindowTitle '快捷键设置' -ButtonName '✎' -ButtonIndex 2 -WaitMs 1800

# 4.6 关闭模态弹窗（取消/关闭按钮）
pwsh -NoProfile -File $shot -Action ClickButton -ProcessId $appPid -WindowTitle '编辑快捷键' -ButtonName '取消' -WaitMs 800
```

操作要点：

- `-WindowTitle` 先做精确匹配，无匹配时再做子串匹配；同名窗口可用 `-TitleIndex` 选择。
- 截图前脚本会 `SetForegroundWindow` 并等待 `-WaitMs`，避免刚 `MoveWindow` 后标题栏最小化/最大化/关闭按钮未重绘而缺失。
- WPF 弹窗若启用"窗口尺寸记忆"，同一类弹窗会共用上次尺寸；每张图截图前用 `-Width/-Height` 显式覆盖，无需关闭尺寸记忆功能。
- 关闭模态弹窗后，再回到上一级窗口操作；批次之间可用 `ListWindows` 确认当前窗口列表。
- 仅当 PrintWindow 返回全黑/失败时才考虑 `-ScreenCapture`（屏幕抓取作为兜底；圆角处可能带入桌面背景）。

### 5. 检查截图（必做）

逐张查看输出图片（使用图片查看工具）并确认：

- 无黑边、无桌面背景条，四角圆角干净
- 标题栏窗口控制按钮（最小化/最大化/关闭）完整
- 文本未被截断（必要时应加宽窗口截图，如组合动作说明文字过长）
- 内容完整、无多余滚动条或滚动条符合预期
- 能体现本次最新功能与界面修改

不合格时调整 `-Width/-Height` / `-WaitMs` 重新截图；确认所有图片尺寸与命名合理后再复制到 `docs/screenshots/`。

### 6. 更新 README 并验证

- 同步更新 `README.md` 与 `README.en.md` 的截图章节：替换旧图引用、新增截图引用，并配简短功能说明（中英文保持一致）。
- 搜索确认所有引用路径都存在、没有残留旧图引用。
- 本仓库中纯文档/截图（`.agents/`、`docs/`、`README*.md`）改动且上次发布成功时通常无需升版本或打 tag，遵循 `AGENTS.md` / `release-publish` 规则。

### 7. 清理

```powershell
$appPid = [int](Get-Content (Join-Path $env:TEMP 'sm-shots\pid.txt'))
Stop-Process -Id $appPid -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:TEMP 'sm-shots') -Recurse -Force -ErrorAction SilentlyContinue
```

确认没有残留的 `ScreenManagement` 进程，`git status` 仅包含预期的 README 与截图文件。

## ScreenManagement 已验证截图配方

| 截图 | 窗口标题 | 外框尺寸（物理像素） | 展示要点 |
|---|---|---|---|
| `docs/screenshots/main-window.png` | `Screen Management` | 默认（约 907x754，125% 缩放） | 显示器卡片亮度滑块与曲线下拉、快捷模式按钮 |
| `docs/screenshots/brightness-curve.png` | `亮度曲线与节律设置` | `1209x1100` | 曲线预设库、24 小时画布、节点列表、自动频率 |
| `docs/screenshots/hotkey-settings.png` | `快捷键设置` | `734x700` | 3 条快捷键、↑↓✎🗑 按钮、状态恢复 |
| `docs/screenshots/hotkey-edit-composite.png` | `编辑快捷键`（第 1 个 ✎） | `760x960` | 显示模式/HDR/亮度子动作、执行延迟、子动作排序 |
| `docs/screenshots/hotkey-edit-brightness.png` | `编辑快捷键`（第 3 个 ✎） | `659x885` | 曲线/固定亮度、延迟、多显示器选择、管理曲线入口 |

演示配置建议：快捷键 `游戏模式`（Ctrl+E 组合动作）/`办公模式`（Ctrl+Q 组合动作）/`看视频模式`（Ctrl+W 独立亮度曲线）；曲线 `默认节律曲线`、`白天办公`、`夜间护眼`；`enableStateRestore=true`；`brightnessUpdateIntervalMinutes=15`。

## 常见问题

详细原理、故障排查与代码片段见 [references/troubleshooting.md](./references/troubleshooting.md)，核心要点：

- **截图黑边/错位**：必须用 `GetWindowRect` 完整外框 + `PrintWindow(hwnd, hdc, 2)` 捕获，再按多条中线/采样线检测纯黑边框裁剪；不要用 DWM 扩展边框当作位图尺寸，也不要用全局非黑包围盒（标题栏横跨整宽会使左右黑边裁剪失败）。
- **坐标/分辨率不对**：脚本启动即调用 `SetProcessDpiAwarenessContext(-4)`；125% 缩放下截图与 UIA 坐标均为物理像素。
- **点击模态按钮卡住**：不要用 `InvokePattern.Invoke()` 点开模态窗口的按钮，改用 `SetCursorPos` + `mouse_event` 真实鼠标点击，脚本已封装为 `-Action ClickButton`。
- **PowerShell 7 Add-Type 限制**：`-MemberDefinition` 不支持 `using`，需要完整源码时用 `-TypeDefinition`；不要在 C# 中直接使用 `Bitmap`/`Graphics`（.NET 10 的 PS 7.7 需要额外引用 `System.Private.Windows.*`），GDI+ 操作留在 PowerShell，C# 只放 P/Invoke 与字节数组扫描。
