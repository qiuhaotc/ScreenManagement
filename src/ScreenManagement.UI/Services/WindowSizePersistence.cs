using System.Windows;
using ScreenManagement.Business.Models;

namespace ScreenManagement.UI.Services;

/// <summary>
/// 设置窗口尺寸的记忆与屏幕工作区保护辅助。
/// 窗口尺寸按 WPF 设备无关像素保存，恢复时限制在当前屏幕工作区内，防止更换低分辨率屏幕后窗口超出屏幕。
/// </summary>
internal static class WindowSizePersistence
{
    /// <summary>与屏幕工作区边缘保留的安全间距</summary>
    private const double WorkAreaMargin = 24;

    /// <summary>按已保存尺寸（无记录则按默认尺寸）设置窗口宽高，并钳制到当前屏幕工作区最大值</summary>
    public static void Apply(Window window, WindowSizeConfig? saved, double defaultWidth, double defaultHeight)
    {
        var workArea = SystemParameters.WorkArea;
        double maxWidth = workArea.Width > WorkAreaMargin ? workArea.Width - WorkAreaMargin : 0;
        double maxHeight = workArea.Height > WorkAreaMargin ? workArea.Height - WorkAreaMargin : 0;

        var (width, height) = WindowSizeConfig.Resolve(
            saved,
            defaultWidth,
            defaultHeight,
            window.MinWidth,
            window.MinHeight,
            maxWidth,
            maxHeight);

        // 小屏下窗口最小尺寸也可能超出工作区，此时同步下调最小尺寸，确保窗口不会超过屏幕最大值
        if (maxWidth > 0)
            window.MinWidth = Math.Min(window.MinWidth, maxWidth);
        if (maxHeight > 0)
            window.MinHeight = Math.Min(window.MinHeight, maxHeight);

        window.Width = width;
        window.Height = height;
    }

    /// <summary>获取窗口正常状态下的尺寸（最大化/最小化时取还原后的正常尺寸）</summary>
    public static (double Width, double Height) GetNormalSize(Window window)
    {
        if (window.WindowState == WindowState.Normal)
        {
            double width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
            double height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
            return (width, height);
        }

        var bounds = window.RestoreBounds;
        if (bounds.Width > 0 && bounds.Height > 0)
            return (bounds.Width, bounds.Height);

        return (window.Width, window.Height);
    }

    /// <summary>将窗口当前尺寸转换为可持久化的配置；无效尺寸返回 null</summary>
    public static WindowSizeConfig? Capture(Window window)
    {
        var (width, height) = GetNormalSize(window);
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(height) || height <= 0)
            return null;

        return new WindowSizeConfig
        {
            Width = Math.Round(width),
            Height = Math.Round(height)
        };
    }
}
