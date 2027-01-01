# WPF 截图技术细节与故障排查

## 1. 为什么这样截图

### 1.1 使用 PrintWindow(PW_RENDERFULLCONTENT)

WPF 使用硬件加速/DirectComposition 渲染，普通屏幕抓取容易受窗口遮挡、VS Code 背景、DWM 阴影影响。推荐：

```
PrintWindow(hwnd, hdc, 2)   // 2 = PW_RENDERFULLCONTENT
```

- 位图尺寸必须使用 `GetWindowRect` 得到的**完整窗口外框**（包含 Windows 10/11 不可见的 8~9px 缩放边框）。
- 不要直接按 `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)` 的尺寸创建位图：实际内容区域比 DWM 边框再内缩约 1px，直接按该尺寸捕获会错位并在左侧/底部留下黑带。
- 全屏截图（`CopyFromScreen`）只在 PrintWindow 返回全黑/失败时作为 `-ScreenCapture` 兜底；正常情况优先 PrintWindow。

### 1.2 裁剪不可见边框

完整外框捕获后，内容四周会有纯黑（RGB=0,0,0）的不可见缩放边框，在 125% 缩放下实测为：

```
left=9, top=0, right=9, bottom=9  （单位：物理像素）
```

在 100% 缩放下数值会略小（约 7~9px）。脚本 `WpfShot.Insets.Find` 通过扫描**多条行/列采样线**（25%、50%、75% 位置）检测每条线上的首个非黑像素并取最小值，再裁剪出真实内容。

不要把"全图非黑像素包围盒"当作裁剪依据：Windows 11 标题栏背景会横跨整个外框宽度，导致最小/最大 X 仍是 0 和 width-1，左右黑边无法去除。

如果应用是深色主题且内容边缘纯黑，多采样线取最小值可降低误判；若截图内容检测失败（insets 超过 100px 或裁剪后宽高 ≤0），脚本会抛错，此时检查窗口是否真被渲染，或使用 `-ScreenCapture`。

### 1.3 圆角纯黑像素修复

Windows 11 窗口有圆角，PrintWindow 在圆角透明区域会留纯黑像素。裁剪后脚本在四个角 14x14 区域内，把纯黑像素替换为同一行向窗口中心方向最近的非黑像素颜色（通常是浅色标题栏或窗口背景色）。这样无需额外遮罩即可消除圆角黑角。

如果替换后仍显突兀，可在 PowerShell 中重新采样更合理的颜色或扩大 `r` 值；深色主题下需确认不会误改内容里的纯黑像素（当前实现仅在四角 14x14 范围处理）。

## 2. DPI 与坐标

- 脚本启动立即调用：

```powershell
[void][WpfShot.Native]::SetProcessDpiAwarenessContext([IntPtr](-4))  # PER_MONITOR_AWARE_V2
```

- 未设置 DPI 感知时，高缩放下 `GetWindowRect` / UIA `BoundingRectangle` 会被虚拟化为逻辑像素，而 WPF 实际渲染是物理像素，导致截图分辨率偏低、鼠标点击位置错位。
- 125% 缩放（如 3840x2160 物理屏幕，系统逻辑分辨率 3072x1728）下：
  - 窗口 XAML 尺寸 `740x610` DIP → 物理外框约 `925x763` → 裁剪后内容约 `907x754`。
  - `MoveWindow` 的 `-Width/-Height` 也是**物理外框像素**；传 `1209x1100` 得到约 `1191x1091` 的裁剪后内容图。
- 如果 PowerShell 进程在调用 DPI API 前已由宿主设定为 DPI unaware，`SetProcessDpiAwarenessContext` 可能返回 false；使用独立 `pwsh -NoProfile -File` 进程可保证脚本最先执行该调用。

## 3. UI Automation 与模态窗口

### 3.1 查找按钮

使用 `UIAutomationClient` / `UIAutomationTypes`（PowerShell 7 可用 `Add-Type -AssemblyName` 加载）：

```powershell
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
$cond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)
$buttons = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
```

- WPF `Button.Content` 文本就是 UIA `Name`（如 `☀ 亮度曲线`、`✎`、`取消`）。
- 某些组合框/滚动条的内部 Button 没有名称（`Name` 为空）或边界无效，`WpfShot.ps1` 会过滤无效边界，并在 `ListButtons` 输出索引以便 `ClickButton` 选择（例如 3 个 `✎` 按钮按 UI 树顺序索引 0/1/2）。
- 同名按钮选择前先运行 `-Action ListButtons` 确认顺序，例如快捷键列表的 `✎` 顺序与列表项一致。

### 3.2 为什么不用 InvokePattern 点击模态窗口入口

打开模态窗口的按钮（如主窗口的「亮度曲线」）执行 `ShowDialog()`，会阻塞 WPF UI 线程并进入嵌套消息循环；UIA `InvokePattern.Invoke()` 可能一直等待/超时。改用真实鼠标事件：

```csharp
SetForegroundWindow(hwnd);
SetCursorPos(x, y);
mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // left down
mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // left up
```

点击前先将目标窗口置前并等待 200ms，坐标取 UIA `BoundingRectangle` 中心。点击调用会立即返回，模态窗口在应用自身线程打开，再由下一次独立脚本调用截图。

### 3.3 每次操作使用独立 pwsh 进程

- 同一 PowerShell 会话中 `Add-Type` 定义过的类型无法重新定义；修改脚本中的 C# 后再次 dot-source 不会生效（会沿用旧类型）。
- 独立 `pwsh -NoProfile -File WpfShot.ps1 ...` 避免类型残留，也避免模态操作与截图时序耦合。
- 在持久终端里测试时曾用 `$pid2` 保存进程号：PowerShell 的 `$PID` 是只读自动变量，不能用 `$pid = ...` 赋值。

## 4. PowerShell 7 与 Add-Type 注意

- `Add-Type -MemberDefinition` 只接受类成员片段，**不能包含 `using` 指令**；多行完整 C# 代码应使用 `Add-Type -TypeDefinition @' ... '@`。
- 在 .NET 10（PowerShell 7.7）下，Add-Type 编译引用 `System.Drawing.Bitmap` / `Graphics` 的 C# 代码会报缺少 `System.Private.Windows.GdiPlus` / `System.Private.Windows.Core` 引用。
  - 解决：C# 只定义 P/Invoke 与基础数组扫描（不引用 System.Drawing）；
  - `Bitmap`、`Graphics`、`LockBits`、`Clone`、`GetPixel/SetPixel`、`Save` 全部在 PowerShell 脚本中直接调用（运行时已加载 System.Drawing.Common）。
- 使用 `LockBits` 读取像素并交给 C# 扫描比 PowerShell 逐像素 `GetPixel` 循环快很多。

## 5. WPF 应用运行与配置隔离

- `ConfigService` 以 `AppContext.BaseDirectory` 为配置目录，即 `config.json` 位于 exe 同目录。复制构建输出到 `$env:TEMP\...\app` 后运行副本即可完全隔离真实用户配置。
- 示例子进程会读取并写回窗口尺寸（窗口尺寸记忆功能）：
  - 关闭窗口时保存 `Width/Height` 到临时 config.json；
  - `HotkeyEditDialog` 是新建弹窗，但共享同一个 `hotkeyEditWindowSize` 字段，因此打开不同类型的编辑弹窗会继承上次尺寸——**每次截图前都要显式 `-Width/-Height`**，不要依赖记忆值。
- 启动后需等待主窗口完成 `Loaded` 异步刷新：显示器枚举 + 亮度能力探测（含 HDR/DDC/CI/WMI），ScreenManagement 实测 5 秒左右；可先 `ListWindows` 确认主窗口已出现，再等 1~2 秒截图。
- 演示配置中的显示器 `DeviceId` 必须与本机一致，否则亮度动作的目标显示器勾选/列表会为空；可用 `Get-CimInstance Win32_PnPEntity` 或 `WmiMonitorID` 获取型号，并按 `\\?\DISPLAY#<型号>#...#{...}` 格式写配置缓存。
- 窗口外框尺寸变化后立即截图可能出现标题栏最小化/最大化/关闭按钮未重绘：`WpfShot.ps1` 在 `MoveWindow` 后等待 600ms，再 `SetForegroundWindow` 并等待 `-WaitMs`（默认 800ms）；仍缺失时增大 `-WaitMs` 重新截图。

## 6. 常见界面问题处理

| 现象 | 原因/处理 |
|---|---|
| 截图左右/底部有黑带 | 使用了 DWM 边框尺寸而非完整 `GetWindowRect`，或裁剪用全局包围盒。改用脚本当前算法。 |
| 截图尺寸只有预期 80% | 未设置 DPI 感知（125% 缩放时逻辑像素 0.8×）。确认脚本 `SetProcessDpiAwarenessContext(-4)` 已执行且运行于独立 pwsh 进程。 |
| 标题栏右上角空白 | 刚 `MoveWindow` 或窗口未激活就截图。激活窗口并等待 600~1000ms。 |
| 某入口按钮点了没反应 | 坐标被其他窗口遮挡或未置前；脚本点击前会 `SetForegroundWindow`，也可先截图/`ListButtons` 确认坐标与名称。 |
| 弹窗说明文字被截断 | 窗口默认宽度不够。如组合动作说明文字在 540 DIP 默认宽度下会截断，可 `-Width 760 -Height 960` 加宽后重截。 |
| 自定义窗口记忆导致新截图尺寸不对 | 每次 `Capture` 前显式传 `-Width/-Height` 物理外框尺寸。 |
| 对模态按钮调用 UIA Invoke 很长时间无返回 | 改用真实鼠标点击（`-Action ClickButton`）。 |

## 7. 输出检查清单

- [ ] 图片不含黑边/桌面背景，四角圆角自然
- [ ] 标题栏控制按钮完整，窗口位于最前
- [ ] 文本完整（无省略/裁切），控件/列表无意外滚动条
- [ ] 覆盖本次最新功能与界面修改
- [ ] 文件名语义化，路径已在 `README.md` / `README.en.md` 中引用且存在
- [ ] 已停止临时应用进程并清理 `%TEMP%` 临时目录
