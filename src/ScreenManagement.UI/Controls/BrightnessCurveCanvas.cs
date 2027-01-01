using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;
using ScreenManagement.UI.ViewModels;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace ScreenManagement.UI.Controls;

/// <summary>
/// 24 小时可视化亮度曲线拖拽编辑画布控件。
/// 支持拖拽控制点（5 分钟步进吸附）、点击空白处新增节点、右键节点删除、实时当前时间线展示。
/// </summary>
public sealed class BrightnessCurveCanvas : FrameworkElement
{
    private const double PadLeft = 44;
    private const double PadRight = 18;
    private const double PadTop = 26;
    private const double PadBottom = 28;
    private const double HitRadius = 12;
    private const int DragSnapMinutes = 5;

    private static readonly WpfPen GridPen = CreateFrozenPen(WpfColor.FromRgb(230, 232, 236), 1.0, dashed: true);
    private static readonly WpfPen AxisPen = CreateFrozenPen(WpfColor.FromRgb(200, 204, 210), 1.0, dashed: false);
    private static readonly WpfPen CurvePen = CreateFrozenPen(WpfColor.FromRgb(0, 120, 212), 2.4, dashed: false);
    private static readonly WpfPen NowLinePen = CreateFrozenPen(WpfColor.FromRgb(230, 126, 34), 1.5, dashed: true);
    private static readonly WpfPen PointStrokePen = CreateFrozenPen(WpfColor.FromRgb(0, 120, 212), 2.2, dashed: false);
    private static readonly WpfPen SelectedHaloPen = CreateFrozenPen(WpfColor.FromArgb(90, 0, 120, 212), 4.5, dashed: false);
    private static readonly WpfPen GhostStrokePen = CreateFrozenPen(WpfColor.FromArgb(130, 0, 120, 212), 1.6, dashed: true);

    private static readonly WpfBrush CanvasBgBrush = CreateFrozenBrush(WpfColor.FromRgb(252, 253, 255));
    private static readonly WpfBrush AxisTextBrush = CreateFrozenBrush(WpfColor.FromRgb(105, 108, 114));
    private static readonly WpfBrush NowAccentBrush = CreateFrozenBrush(WpfColor.FromRgb(230, 126, 34));
    private static readonly WpfBrush NowPillBgBrush = CreateFrozenBrush(WpfColor.FromArgb(235, 255, 244, 232));
    private static readonly WpfBrush TooltipBgBrush = CreateFrozenBrush(WpfColor.FromArgb(230, 32, 34, 38));
    private static readonly WpfBrush SelectedFillBrush = CreateFrozenBrush(WpfColor.FromRgb(0, 120, 212));
    private static readonly WpfFontFamily AppFontFamily = new("pack://application:,,,/ScreenManagement;component/Resources/Fonts/HarmonyOS_Sans_SC/#HarmonyOS Sans SC");
    private static readonly Typeface LabelTypeface = new(AppFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface BoldTypeface = new(AppFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private BrightnessCurvePointViewModel? _draggingPoint;
    private BrightnessCurvePointViewModel? _hoveredPoint;

    public static readonly DependencyProperty PointsProperty =
        DependencyProperty.Register(
            nameof(Points),
            typeof(ObservableCollection<BrightnessCurvePointViewModel>),
            typeof(BrightnessCurveCanvas),
            new FrameworkPropertyMetadata(null, OnPointsChanged));

    public static readonly DependencyProperty SelectedPointProperty =
        DependencyProperty.Register(
            nameof(SelectedPoint),
            typeof(BrightnessCurvePointViewModel),
            typeof(BrightnessCurveCanvas),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CurrentMinutesProperty =
        DependencyProperty.Register(
            nameof(CurrentMinutes),
            typeof(double),
            typeof(BrightnessCurveCanvas),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public ObservableCollection<BrightnessCurvePointViewModel>? Points
    {
        get => (ObservableCollection<BrightnessCurvePointViewModel>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public BrightnessCurvePointViewModel? SelectedPoint
    {
        get => (BrightnessCurvePointViewModel?)GetValue(SelectedPointProperty);
        set => SetValue(SelectedPointProperty, value);
    }

    public double CurrentMinutes
    {
        get => (double)GetValue(CurrentMinutesProperty);
        set => SetValue(CurrentMinutesProperty, value);
    }

    /// <summary>点击画布空白区域时请求新增控制点</summary>
    public event Action<int, int>? PointAddRequested;

    /// <summary>右键点击控制点时请求删除控制点</summary>
    public event Action<BrightnessCurvePointViewModel>? PointRemoveRequested;

    /// <summary>拖拽结束通知（可用于触发排序）</summary>
    public event Action? DragCompleted;

    public BrightnessCurveCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var canvas = (BrightnessCurveCanvas)d;
        if (e.OldValue is ObservableCollection<BrightnessCurvePointViewModel> oldCol)
        {
            oldCol.CollectionChanged -= canvas.OnPointsCollectionChanged;
            foreach (var p in oldCol)
                p.PropertyChanged -= canvas.OnPointPropertyChanged;
        }

        if (e.NewValue is ObservableCollection<BrightnessCurvePointViewModel> newCol)
        {
            newCol.CollectionChanged += canvas.OnPointsCollectionChanged;
            foreach (var p in newCol)
                p.PropertyChanged += canvas.OnPointPropertyChanged;
        }

        canvas._draggingPoint = null;
        canvas._hoveredPoint = null;
        canvas.InvalidateVisual();
    }

    private void OnPointsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (BrightnessCurvePointViewModel p in e.OldItems)
                p.PropertyChanged -= OnPointPropertyChanged;
        }

        if (e.NewItems != null)
        {
            foreach (BrightnessCurvePointViewModel p in e.NewItems)
                p.PropertyChanged += OnPointPropertyChanged;
        }

        InvalidateVisual();
    }

    private void OnPointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        InvalidateVisual();
    }

    private WpfRect GetPlotRect()
    {
        double w = Math.Max(40, ActualWidth - PadLeft - PadRight);
        double h = Math.Max(40, ActualHeight - PadTop - PadBottom);
        return new WpfRect(PadLeft, PadTop, w, h);
    }

    private WpfPoint DataToScreen(double minutes, double brightness, WpfRect plot)
    {
        double x = plot.Left + Math.Clamp(minutes / 1440.0, 0.0, 1.0) * plot.Width;
        double y = plot.Bottom - Math.Clamp(brightness / 100.0, 0.0, 1.0) * plot.Height;
        return new WpfPoint(x, y);
    }

    private (int Minutes, int Brightness) ScreenToData(WpfPoint pt, WpfRect plot)
    {
        double normX = Math.Clamp((pt.X - plot.Left) / plot.Width, 0.0, 1.0);
        double normY = Math.Clamp((plot.Bottom - pt.Y) / plot.Height, 0.0, 1.0);

        int rawMins = (int)Math.Round(normX * 1440.0 / DragSnapMinutes) * DragSnapMinutes;
        int minutes = Math.Clamp(rawMins, 0, 1440 - DragSnapMinutes);
        int brightness = Math.Clamp((int)Math.Round(normY * 100.0), 0, 100);
        return (minutes, brightness);
    }

    private BrightnessCurvePointViewModel? HitTestPoint(WpfPoint mousePos, WpfRect plot)
    {
        if (Points == null || Points.Count == 0)
            return null;

        BrightnessCurvePointViewModel? closest = null;
        double minDist = HitRadius;

        foreach (var p in Points)
        {
            var pos = DataToScreen(p.MinutesOfDay, p.Brightness, plot);
            double dist = (pos - mousePos).Length;
            if (dist <= minDist)
            {
                minDist = dist;
                closest = p;
            }
        }

        return closest;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pos = e.GetPosition(this);
        var plot = GetPlotRect();

        var hit = HitTestPoint(pos, plot);
        if (hit != null)
        {
            SelectedPoint = hit;
            _draggingPoint = hit;
            CaptureMouse();
            Cursor = System.Windows.Input.Cursors.SizeAll;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        // 点击绘图区内空白位置 → 新增控制点
        if (plot.Contains(pos))
        {
            var (mins, brightness) = ScreenToData(pos, plot);
            mins = AvoidDuplicateMinute(mins, excluding: null);
            PointAddRequested?.Invoke(mins, brightness);
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        var plot = GetPlotRect();

        if (_draggingPoint != null && e.LeftButton == MouseButtonState.Pressed)
        {
            var (mins, brightness) = ScreenToData(pos, plot);
            mins = AvoidDuplicateMinute(mins, excluding: _draggingPoint);
            _draggingPoint.SetFromCanvas(mins, brightness);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        var hit = HitTestPoint(pos, plot);
        if (!ReferenceEquals(hit, _hoveredPoint))
        {
            _hoveredPoint = hit;
            Cursor = hit != null
                ? System.Windows.Input.Cursors.Hand
                : (plot.Contains(pos) ? System.Windows.Input.Cursors.Cross : System.Windows.Input.Cursors.Arrow);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_draggingPoint != null)
        {
            _draggingPoint = null;
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            Cursor = System.Windows.Input.Cursors.Arrow;
            DragCompleted?.Invoke();
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var pos = e.GetPosition(this);
        var plot = GetPlotRect();
        var hit = HitTestPoint(pos, plot);
        if (hit != null)
        {
            PointRemoveRequested?.Invoke(hit);
            e.Handled = true;
        }
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_draggingPoint == null && _hoveredPoint != null)
        {
            _hoveredPoint = null;
            Cursor = System.Windows.Input.Cursors.Arrow;
            InvalidateVisual();
        }
    }

    private int AvoidDuplicateMinute(int candidate, BrightnessCurvePointViewModel? excluding)
    {
        if (Points == null)
            return candidate;

        var used = Points
            .Where(p => !ReferenceEquals(p, excluding))
            .Select(p => p.MinutesOfDay)
            .ToHashSet();

        if (!used.Contains(candidate))
            return candidate;

        for (int offset = DragSnapMinutes; offset < 1440; offset += DragSnapMinutes)
        {
            if (candidate + offset <= 1435 && !used.Contains(candidate + offset))
                return candidate + offset;
            if (candidate - offset >= 0 && !used.Contains(candidate - offset))
                return candidate - offset;
        }

        return candidate;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 60 || ActualHeight < 60)
            return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var plot = GetPlotRect();

        // 1. 背景与边框
        dc.DrawRoundedRectangle(CanvasBgBrush, AxisPen, new WpfRect(0, 0, ActualWidth, ActualHeight), 6, 6);

        // 2. 水平网格与 Y 轴百分比刻度
        for (int pct = 0; pct <= 100; pct += 25)
        {
            double y = DataToScreen(0, pct, plot).Y;
            dc.DrawLine(pct == 0 ? AxisPen : GridPen, new WpfPoint(plot.Left, y), new WpfPoint(plot.Right, y));

            var label = CreateText($"{pct}%", 10.5, AxisTextBrush, dpi, bold: false);
            dc.DrawText(label, new WpfPoint(plot.Left - label.Width - 6, y - label.Height / 2));
        }

        // 3. 垂直网格与 X 轴时间刻度（每 3 小时）
        for (int hour = 0; hour <= 24; hour += 3)
        {
            double x = DataToScreen(hour * 60.0, 0, plot).X;
            dc.DrawLine(hour is 0 or 24 ? AxisPen : GridPen, new WpfPoint(x, plot.Top), new WpfPoint(x, plot.Bottom));

            var label = CreateText($"{hour:D2}:00", 10.5, AxisTextBrush, dpi, bold: false);
            double lx = Math.Clamp(x - label.Width / 2, 2, ActualWidth - label.Width - 2);
            dc.DrawText(label, new WpfPoint(lx, plot.Bottom + 6));
        }

        // 4. 采样并绘制平滑 PCHIP 周期曲线及下方渐变填充
        var modelPoints = Points?
            .Select(p => new BrightnessCurvePoint { MinutesOfDay = p.MinutesOfDay, Brightness = p.Brightness })
            .ToList();

        if (modelPoints != null && modelPoints.Count > 0)
        {
            var samples = BrightnessCurveEvaluator.SampleCurve(modelPoints, intervals: 288);
            var curveGeo = new StreamGeometry();
            var fillGeo = new StreamGeometry();

            using (var cCtx = curveGeo.Open())
            using (var fCtx = fillGeo.Open())
            {
                var firstPt = DataToScreen(samples[0].Minutes, samples[0].Brightness, plot);
                cCtx.BeginFigure(firstPt, isFilled: false, isClosed: false);
                fCtx.BeginFigure(new WpfPoint(firstPt.X, plot.Bottom), isFilled: true, isClosed: true);
                fCtx.LineTo(firstPt, isStroked: false, isSmoothJoin: false);

                for (int i = 1; i < samples.Count; i++)
                {
                    var sp = DataToScreen(samples[i].Minutes, samples[i].Brightness, plot);
                    cCtx.LineTo(sp, isStroked: true, isSmoothJoin: true);
                    fCtx.LineTo(sp, isStroked: false, isSmoothJoin: true);
                }

                fCtx.LineTo(new WpfPoint(plot.Right, plot.Bottom), isStroked: false, isSmoothJoin: false);
            }

            curveGeo.Freeze();
            fillGeo.Freeze();

            var fillBrush = new LinearGradientBrush(
                WpfColor.FromArgb(62, 0, 120, 212),
                WpfColor.FromArgb(6, 0, 120, 212),
                new WpfPoint(0, 0),
                new WpfPoint(0, 1));
            fillBrush.Freeze();

            dc.DrawGeometry(fillBrush, null, fillGeo);
            dc.DrawGeometry(null, CurvePen, curveGeo);

            // 5. 当前时间竖线 + 曲线交点 + 顶部实时读数胶囊
            double nowMins = ((CurrentMinutes % 1440.0) + 1440.0) % 1440.0;
            double nowBrightness = BrightnessCurveEvaluator.EvaluateExact(modelPoints, nowMins);
            var nowPt = DataToScreen(nowMins, nowBrightness, plot);

            dc.DrawLine(NowLinePen, new WpfPoint(nowPt.X, plot.Top), new WpfPoint(nowPt.X, plot.Bottom));
            dc.DrawEllipse(NowAccentBrush, null, nowPt, 4.2, 4.2);

            int nowH = (int)(nowMins / 60);
            int nowM = (int)(nowMins % 60);
            int nowPct = (int)Math.Round(nowBrightness, MidpointRounding.AwayFromZero);
            var nowLabel = CreateText($"当前 {nowH:D2}:{nowM:D2} · {nowPct}%", 10.5, NowAccentBrush, dpi, bold: true);
            double pillW = nowLabel.Width + 12;
            double pillH = nowLabel.Height + 4;
            double pillX = Math.Clamp(nowPt.X - pillW / 2, plot.Left, plot.Right - pillW);
            double pillY = 3;
            dc.DrawRoundedRectangle(NowPillBgBrush, null, new WpfRect(pillX, pillY, pillW, pillH), 8, 8);
            dc.DrawText(nowLabel, new WpfPoint(pillX + 6, pillY + 2));
        }

        // 6. 绘制可拖拽控制点
        if (Points != null)
        {
            foreach (var p in Points)
            {
                var pt = DataToScreen(p.MinutesOfDay, p.Brightness, plot);
                bool isSelected = ReferenceEquals(p, SelectedPoint);
                bool isHovered = ReferenceEquals(p, _hoveredPoint);
                bool isDragging = ReferenceEquals(p, _draggingPoint);

                if (isSelected || isDragging)
                {
                    dc.DrawEllipse(null, SelectedHaloPen, pt, 8.5, 8.5);
                }

                double r = (isSelected || isHovered || isDragging) ? 6.5 : 5.2;
                WpfBrush fill = (isSelected || isDragging) ? SelectedFillBrush : WpfBrushes.White;
                dc.DrawEllipse(fill, PointStrokePen, pt, r, r);

                // 00:00 节点在右端 24:00 同步绘制周期镜像点
                if (p.MinutesOfDay == 0)
                {
                    var mirrorPt = DataToScreen(1440.0, p.Brightness, plot);
                    dc.DrawEllipse(WpfBrushes.White, GhostStrokePen, mirrorPt, 4.5, 4.5);
                }
            }

            // 7. 拖拽或悬停时的数值浮标
            var tipTarget = _draggingPoint ?? _hoveredPoint;
            if (tipTarget != null)
            {
                var pt = DataToScreen(tipTarget.MinutesOfDay, tipTarget.Brightness, plot);
                var tipText = CreateText($"{tipTarget.TimeDisplay} · {tipTarget.Brightness}%", 11, WpfBrushes.White, dpi, bold: true);
                double boxW = tipText.Width + 14;
                double boxH = tipText.Height + 6;
                double boxX = Math.Clamp(pt.X - boxW / 2, plot.Left, plot.Right - boxW);
                double boxY = pt.Y - boxH - 12;
                if (boxY < plot.Top)
                    boxY = pt.Y + 14;

                dc.DrawRoundedRectangle(TooltipBgBrush, null, new WpfRect(boxX, boxY, boxW, boxH), 5, 5);
                dc.DrawText(tipText, new WpfPoint(boxX + 7, boxY + 3));
            }
        }
    }

    private static FormattedText CreateText(string text, double size, WpfBrush brush, double dpi, bool bold) =>
        new(
            text,
            CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            bold ? BoldTypeface : LabelTypeface,
            size,
            brush,
            dpi);

    private static WpfPen CreateFrozenPen(WpfColor color, double thickness, bool dashed)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new WpfPen(brush, thickness);
        if (dashed)
            pen.DashStyle = new DashStyle(new double[] { 4, 3 }, 0);
        pen.Freeze();
        return pen;
    }

    private static WpfBrush CreateFrozenBrush(WpfColor color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
