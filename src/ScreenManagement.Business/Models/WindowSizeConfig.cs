using System.Text.Json.Serialization;

namespace ScreenManagement.Business.Models;

/// <summary>
/// 窗口尺寸记录（WPF 设备无关像素；宽或高非正数表示未记录，使用窗口默认大小）
/// </summary>
public class WindowSizeConfig
{
    /// <summary>窗口宽度</summary>
    public double Width { get; set; }

    /// <summary>窗口高度</summary>
    public double Height { get; set; }

    /// <summary>是否记录了有效的窗口尺寸</summary>
    [JsonIgnore]
    public bool HasValidSize =>
        double.IsFinite(Width) && Width > 0 &&
        double.IsFinite(Height) && Height > 0;

    /// <summary>
    /// 计算实际应用的窗口尺寸：优先使用已保存尺寸，未记录时使用默认尺寸，
    /// 并限制在 [最小尺寸, 最大尺寸] 之间；当屏幕可用区域小于窗口最小尺寸时以最大尺寸为准，避免窗口超出屏幕。
    /// </summary>
    public static (double Width, double Height) Resolve(
        WindowSizeConfig? saved,
        double defaultWidth,
        double defaultHeight,
        double minWidth,
        double minHeight,
        double maxWidth,
        double maxHeight)
    {
        double width = saved is { HasValidSize: true } ? saved.Width : defaultWidth;
        double height = saved is { HasValidSize: true } ? saved.Height : defaultHeight;

        double effectiveMaxWidth = maxWidth > 0 ? maxWidth : double.PositiveInfinity;
        double effectiveMaxHeight = maxHeight > 0 ? maxHeight : double.PositiveInfinity;
        double effectiveMinWidth = Math.Min(minWidth, effectiveMaxWidth);
        double effectiveMinHeight = Math.Min(minHeight, effectiveMaxHeight);

        return (
            Math.Clamp(width, effectiveMinWidth, effectiveMaxWidth),
            Math.Clamp(height, effectiveMinHeight, effectiveMaxHeight));
    }
}
