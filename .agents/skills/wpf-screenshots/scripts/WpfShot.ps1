#requires -Version 7.0
<#
.SYNOPSIS
    WPF 窗口截图与 UI 自动化辅助脚本。

.DESCRIPTION
    通过 PrintWindow(PW_RENDERFULLCONTENT) 捕获 WPF 窗口（含模态对话框），
    自动裁剪 Windows 不可见缩放边框并修复圆角纯黑像素；
    支持通过 UI Automation 枚举按钮并用真实鼠标点击（避免模态窗口阻塞 InvokePattern）；
    支持 MoveWindow 调整窗口物理像素尺寸后再截图。

    每次调用建议使用独立的 PowerShell 7 进程（pwsh -NoProfile -File ...），
    避免同一会话内已加载的 Add-Type 类型无法更新。

.EXAMPLE
    pwsh -NoProfile -File WpfShot.ps1 -Action ListWindows -ProcessId 1234

.EXAMPLE
    pwsh -NoProfile -File WpfShot.ps1 -Action ListButtons -ProcessId 1234 -WindowTitle '快捷键设置'

.EXAMPLE
    pwsh -NoProfile -File WpfShot.ps1 -Action ClickButton -ProcessId 1234 -WindowTitle 'Screen Management' -ButtonName '亮度曲线' -WaitMs 1800

.EXAMPLE
    pwsh -NoProfile -File WpfShot.ps1 -Action Capture -ProcessId 1234 -WindowTitle '亮度曲线与节律设置' -OutputPath 'docs/screenshots/brightness-curve.png' -Width 1209 -Height 1100
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('ListWindows', 'ListButtons', 'ClickButton', 'Capture')]
    [string]$Action,

    [Parameter(Mandatory)]
    [int]$ProcessId,

    [string]$WindowTitle = '',

    [int]$TitleIndex = 0,

    [string]$ButtonName = '',

    [int]$ButtonIndex = 0,

    [string]$OutputPath = '',

    [int]$Width = 0,

    [int]$Height = 0,

    [int]$WaitMs = 800,

    [switch]$ScreenCapture
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not ('WpfShot.Native' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace WpfShot
{
    public static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        public static List<IntPtr> GetProcessWindows(int targetPid)
        {
            var list = new List<IntPtr>();
            EnumWindows((h, l) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if ((int)pid == targetPid && IsWindowVisible(h))
                {
                    var sb = new StringBuilder(256);
                    GetWindowText(h, sb, sb.Capacity);
                    if (sb.Length > 0) list.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static void ClickAt(int x, int y)
        {
            SetCursorPos(x, y);
            System.Threading.Thread.Sleep(60);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            System.Threading.Thread.Sleep(40);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        }
    }

    public static class Insets
    {
        // 在多个横向/纵向采样线上寻找窗口内容与纯黑透明边框的边界，取各采样线结果的最小值。
        // 背景/内容是纯黑时由其它采样线兜底，避免像全局包围盒那样被横跨整宽的标题栏干扰。
        public static int[] Find(byte[] buf, int w, int h, int stride)
        {
            int left = int.MaxValue, right = int.MaxValue, top = int.MaxValue, bottom = int.MaxValue;
            double[] fractions = new double[] { 0.25, 0.5, 0.75 };

            foreach (double f in fractions)
            {
                int y = (int)(h * f);
                if (y < 0) y = 0;
                if (y > h - 1) y = h - 1;
                int ly = ScanFromLeft(buf, stride, y, w);
                if (ly < w && ly < left) left = ly;
                int ry = ScanFromRight(buf, stride, y, w);
                if (ry < w && ry < right) right = ry;

                int x = (int)(w * f);
                if (x < 0) x = 0;
                if (x > w - 1) x = w - 1;
                int tx = ScanFromTop(buf, stride, x, h);
                if (tx < h && tx < top) top = tx;
                int bx = ScanFromBottom(buf, stride, x, h);
                if (bx < h && bx < bottom) bottom = bx;
            }

            if (left == int.MaxValue) left = 0;
            if (right == int.MaxValue) right = 0;
            if (top == int.MaxValue) top = 0;
            if (bottom == int.MaxValue) bottom = 0;
            return new int[] { left, top, right, bottom };
        }

        private static bool IsBlack(byte[] buf, int stride, int x, int y)
        {
            int i = y * stride + x * 4;
            return buf[i] == 0 && buf[i + 1] == 0 && buf[i + 2] == 0;
        }

        private static int ScanFromLeft(byte[] buf, int stride, int y, int w)
        {
            for (int x = 0; x < w; x++) if (!IsBlack(buf, stride, x, y)) return x;
            return w;
        }

        private static int ScanFromRight(byte[] buf, int stride, int y, int w)
        {
            for (int d = 0; d < w; d++) { int x = w - 1 - d; if (!IsBlack(buf, stride, x, y)) return d; }
            return w;
        }

        private static int ScanFromTop(byte[] buf, int stride, int x, int h)
        {
            for (int y = 0; y < h; y++) if (!IsBlack(buf, stride, x, y)) return y;
            return h;
        }

        private static int ScanFromBottom(byte[] buf, int stride, int x, int h)
        {
            for (int d = 0; d < h; d++) { int y = h - 1 - d; if (!IsBlack(buf, stride, x, y)) return d; }
            return h;
        }
    }
}
'@
}

# 尽早设置 Per-Monitor V2 DPI 感知，保证 UIA 坐标与截图像素均为物理像素
[void][WpfShot.Native]::SetProcessDpiAwarenessContext([IntPtr](-4))

function Get-WindowInfos {
    param([int]$TargetPid)
    $result = @()
    foreach ($h in [WpfShot.Native]::GetProcessWindows($TargetPid)) {
        $sb = [System.Text.StringBuilder]::new(256)
        [void][WpfShot.Native]::GetWindowText($h, $sb, $sb.Capacity)
        $rect = New-Object WpfShot.Native+RECT
        [void][WpfShot.Native]::GetWindowRect($h, [ref]$rect)
        $result += [pscustomobject]@{
            Handle = $h
            Title  = $sb.ToString()
            Left   = $rect.Left
            Top    = $rect.Top
            Width  = $rect.Right - $rect.Left
            Height = $rect.Bottom - $rect.Top
        }
    }
    return $result
}

function Find-Window {
    param([int]$TargetPid, [string]$Title, [int]$Index = 0)

    $windows = @(Get-WindowInfos -TargetPid $TargetPid)
    if ($windows.Count -eq 0) {
        throw "进程 $TargetPid 没有可见的顶层窗口。"
    }

    $candidates = $windows
    if (-not [string]::IsNullOrWhiteSpace($Title)) {
        $exact = @($windows | Where-Object { $_.Title -eq $Title })
        if ($exact.Count -gt 0) {
            $candidates = $exact
        } else {
            $candidates = @($windows | Where-Object { $_.Title -like "*$Title*" })
        }
    }

    if ($candidates.Count -eq 0) {
        $titles = ($windows | ForEach-Object { "'$($_.Title)'" }) -join ', '
        throw "未找到标题匹配 '$Title' 的窗口。当前可见窗口: $titles"
    }
    if ($Index -lt 0 -or $Index -ge $candidates.Count) {
        throw "TitleIndex=$Index 超出范围（匹配 $($candidates.Count) 个窗口）。"
    }
    return $candidates[$Index]
}

function Get-WindowButtons {
    param([IntPtr]$Handle)

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($Handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)

    $buttons = @()
    foreach ($element in $all) {
        $r = $element.Current.BoundingRectangle
        $valid = (-not $r.IsEmpty) -and
            [double]::IsFinite($r.Width) -and [double]::IsFinite($r.Height) -and
            [double]::IsFinite($r.X) -and [double]::IsFinite($r.Y) -and
            $r.Width -gt 0 -and $r.Height -gt 0
        if (-not $valid) { continue }
        $buttons += [pscustomobject]@{
            Element = $element
            Name    = $element.Current.Name
            Rect    = $r
        }
    }
    return $buttons
}

function Save-WindowCapture {
    param(
        [IntPtr]$Handle,
        [string]$Path,
        [int]$ResizeWidth = 0,
        [int]$ResizeHeight = 0,
        [int]$DelayMs = 800,
        [switch]$UseScreen
    )

    if ($ResizeWidth -gt 0 -and $ResizeHeight -gt 0) {
        $cur = New-Object WpfShot.Native+RECT
        [void][WpfShot.Native]::GetWindowRect($Handle, [ref]$cur)
        [void][WpfShot.Native]::MoveWindow($Handle, $cur.Left, $cur.Top, $ResizeWidth, $ResizeHeight, $true)
        Start-Sleep -Milliseconds 600
    }

    [void][WpfShot.Native]::SetForegroundWindow($Handle)
    Start-Sleep -Milliseconds $DelayMs

    $rect = New-Object WpfShot.Native+RECT
    [void][WpfShot.Native]::GetWindowRect($Handle, [ref]$rect)
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    if ($w -le 0 -or $h -le 0) { throw "窗口尺寸无效: ${w}x${h}" }

    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        if ($UseScreen) {
            [void][WpfShot.Native]::SetForegroundWindow($Handle)
            Start-Sleep -Milliseconds 300
            $g.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size $w, $h))
        } else {
            $hdc = $g.GetHdc()
            try {
                $ok = [WpfShot.Native]::PrintWindow($Handle, $hdc, 2) # PW_RENDERFULLCONTENT
            } finally {
                $g.ReleaseHdc($hdc)
            }
            if (-not $ok) { throw "PrintWindow 调用失败。" }
        }
    } finally {
        $g.Dispose()
    }

    $data = $bmp.LockBits(
        (New-Object System.Drawing.Rectangle 0, 0, $w, $h),
        [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $buf = New-Object byte[] ($data.Stride * $h)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $buf, 0, $buf.Length)
        $stride = $data.Stride
    } finally {
        $bmp.UnlockBits($data)
    }

    $insets = [WpfShot.Insets]::Find($buf, $w, $h, $stride)
    $cw = $w - $insets[0] - $insets[2]
    $ch = $h - $insets[1] - $insets[3]
    if ($cw -le 0 -or $ch -le 0 -or $insets[0] -gt 100 -or $insets[1] -gt 100 -or
        $insets[2] -gt 100 -or $insets[3] -gt 100) {
        $bmp.Dispose()
        throw "截图内容检测失败（insets=$($insets -join ','), 窗口=${w}x${h}）；PrintWindow 可能返回了全黑图像，可尝试 -ScreenCapture。"
    }

    $dst = $bmp.Clone(
        (New-Object System.Drawing.Rectangle $insets[0], $insets[1], $cw, $ch),
        $bmp.PixelFormat)
    $bmp.Dispose()

    # 修复 Windows 11 圆角透明区产生的纯黑像素：在四角 14x14 范围内用同行最近的非黑像素颜色填充
    $r = 14
    for ($ci = 0; $ci -lt 4; $ci++) {
        $right = ($ci -eq 1 -or $ci -eq 3)
        $bottom = ($ci -ge 2)
        for ($dy = 0; $dy -lt $r; $dy++) {
            $y = if ($bottom) { $ch - 1 - $dy } else { $dy }
            for ($dx = 0; $dx -lt $r; $dx++) {
                $x = if ($right) { $cw - 1 - $dx } else { $dx }
                $c = $dst.GetPixel($x, $y)
                if ($c.R -eq 0 -and $c.G -eq 0 -and $c.B -eq 0) {
                    for ($k = 1; $k -le $r + 10; $k++) {
                        $nx = if ($right) { $x - $k } else { $x + $k }
                        if ($nx -lt 0 -or $nx -ge $cw) { break }
                        $n = $dst.GetPixel($nx, $y)
                        if ($n.R -ne 0 -or $n.G -ne 0 -or $n.B -ne 0) {
                            $dst.SetPixel($x, $y, $n)
                            break
                        }
                    }
                }
            }
        }
    }

    $dir = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($dir) -and -not (Test-Path $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $dst.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $dst.Dispose()
    Write-Output "Saved $Path (${cw}x${ch}, insets=$($insets -join ','))"
}

switch ($Action) {
    'ListWindows' {
        $windows = @(Get-WindowInfos -TargetPid $ProcessId)
        if ($windows.Count -eq 0) {
            Write-Output "进程 $ProcessId 没有可见的顶层窗口。"
        } else {
            $i = 0
            foreach ($win in $windows) {
                Write-Output ("{0,3}: {1} | handle={2} | pos={3},{4} size={5}x{6}" -f `
                    $i, $win.Title, $win.Handle, $win.Left, $win.Top, $win.Width, $win.Height)
                $i++
            }
        }
    }

    'ListButtons' {
        $win = Find-Window -TargetPid $ProcessId -Title $WindowTitle -Index $TitleIndex
        $buttons = @(Get-WindowButtons -Handle $win.Handle)
        Write-Output "Window: '$($win.Title)' (handle=$($win.Handle)), buttons=$($buttons.Count)"
        $i = 0
        foreach ($b in $buttons) {
            Write-Output ("{0,3}: '{1}' | {2},{3} {4}x{5}" -f `
                $i, $b.Name, [int]$b.Rect.X, [int]$b.Rect.Y, [int]$b.Rect.Width, [int]$b.Rect.Height)
            $i++
        }
    }

    'ClickButton' {
        $win = Find-Window -TargetPid $ProcessId -Title $WindowTitle -Index $TitleIndex
        $allButtons = @(Get-WindowButtons -Handle $win.Handle)
        $buttons = if ([string]::IsNullOrWhiteSpace($ButtonName)) {
            $allButtons
        } else {
            @($allButtons | Where-Object { $_.Name -like "*$ButtonName*" })
        }
        if ($buttons.Count -eq 0) {
            $names = ($allButtons | ForEach-Object { "'$($_.Name)'" }) -join ', '
            throw "窗口 '$($win.Title)' 中未找到名称包含 '$ButtonName' 的按钮。现有按钮: $names"
        }
        if ($ButtonIndex -lt 0 -or $ButtonIndex -ge $buttons.Count) {
            throw "ButtonIndex=$ButtonIndex 超出范围（匹配 $($buttons.Count) 个按钮）。"
        }
        $btn = $buttons[$ButtonIndex]
        [void][WpfShot.Native]::SetForegroundWindow($win.Handle)
        Start-Sleep -Milliseconds 200
        $x = [int]($btn.Rect.X + $btn.Rect.Width / 2)
        $y = [int]($btn.Rect.Y + $btn.Rect.Height / 2)
        [WpfShot.Native]::ClickAt($x, $y)
        Start-Sleep -Milliseconds $WaitMs
        Write-Output "Clicked '$($btn.Name)' at $x,$y (window='$($win.Title)')"
    }

    'Capture' {
        if ([string]::IsNullOrWhiteSpace($OutputPath)) {
            throw "-Action Capture 需要 -OutputPath。"
        }
        $win = Find-Window -TargetPid $ProcessId -Title $WindowTitle -Index $TitleIndex
        Save-WindowCapture -Handle $win.Handle -Path $OutputPath -ResizeWidth $Width -ResizeHeight $Height -DelayMs $WaitMs -UseScreen:$ScreenCapture
    }
}
