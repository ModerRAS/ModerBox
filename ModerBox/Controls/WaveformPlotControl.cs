using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.Controls;

/// <summary>按参考 KPF6 / RSA ACgraph 的视觉规则实现的 Avalonia 波形画布。</summary>
public class WaveformPlotControl : Control {
    private static readonly Typeface ViewerTypeface = new(FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
    private static readonly CultureInfo UiCulture = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly SolidColorBrush WhiteBrush = new(Colors.White);
    private const double FontSize = 12;

    private WaveformWorkspace? _workspace;
    private Size _arrangedSize;
    private WaveformCanvasLayout? _layout;
    private bool _draggingCursor1;
    private bool _panning;
    private bool _rangeDragging;
    private Point _lastPointer;
    private int _rangeStart;
    private int _rangeCurrent;

    public WaveformPlotControl() {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public event EventHandler? LayoutMetricsChanged;

    public WaveformWorkspace? Workspace {
        get => _workspace;
        set {
            if (ReferenceEquals(_workspace, value)) return;
            if (_workspace != null) _workspace.Changed -= OnWorkspaceChanged;
            _workspace = value;
            if (_workspace != null) _workspace.Changed += OnWorkspaceChanged;
            RecalculateLayout();
            InvalidateVisual();
            LayoutMetricsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public WaveformCanvasLayout? CurrentLayout {
        get {
            if (_layout == null || Math.Abs(_layout.PageWidth - _arrangedSize.Width) > 0.01 || Math.Abs(_layout.PageHeight - _arrangedSize.Height) > 0.01) RecalculateLayout();
            return _layout;
        }
    }

    public bool IsRangeDragging => _rangeDragging;

    private void OnWorkspaceChanged(object? sender, EventArgs e) {
        RecalculateLayout();
        if (!_draggingCursor1 && !_rangeDragging && !_panning) {
            Cursor = new Cursor(_workspace?.RangeSelectMode == true ? StandardCursorType.SizeWestEast : StandardCursorType.Cross);
        }
        InvalidateVisual();
        LayoutMetricsChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override Size ArrangeOverride(Size finalSize) {
        Size arranged = base.ArrangeOverride(finalSize);
        _arrangedSize = arranged;
        RecalculateLayout();
        LayoutMetricsChanged?.Invoke(this, EventArgs.Empty);
        return arranged;
    }

    private WaveformCanvasLayout? RecalculateLayout() {
        WaveformWorkspace? ws = _workspace;
        if (ws == null || _arrangedSize.Width <= 0 || _arrangedSize.Height <= 0) return _layout = null;
        WaveformPage? page = ws.ActivePage;
        double left = ComputeLeftMargin(page);
        double right = ComputeRightMargin(ws, page);
        _layout = WaveformLayout.Calculate(page, _arrangedSize.Width, _arrangedSize.Height, left, bottom: WaveformLayout.BottomMargin, right: right);
        return _layout;
    }

    private double ComputeRightMargin(WaveformWorkspace ws, WaveformPage? page) {
        double margin = WaveformLayout.RightMargin;
        if (!ws.ShowPrimaryValues || page == null) return margin;
        // 一次值换算后读数可能明显变宽；按实际标签测量右边距，避免大数值标签被卡片右缘裁掉。
        string format = "0." + new string('0', Math.Clamp((int)Math.Round(ws.ValueDecimals), 0, 4));
        foreach (var group in page.Groups.Where(g => g.IsAnalog)) {
            foreach (var trace in group.Traces.Where(t => t.Visible && t.Channel.IsAnalog)) {
                double width = MeasureWidth(BuildAnalogValueLabel(ws, trace, format));
                margin = Math.Max(margin, Math.Ceiling(width) + 10);
            }
        }
        return Math.Min(margin, Math.Max(80, _arrangedSize.Width * 0.35));
    }

    private static FormattedText Text(string text, IBrush brush, double fontSize = FontSize) =>
        new(text ?? "", UiCulture, FlowDirection.LeftToRight, ViewerTypeface, fontSize, brush);

    private static double MeasureWidth(string text) => Text(text ?? "", WhiteBrush).Width;

    private static double ComputeLeftMargin(WaveformPage? page) {
        if (page == null) return 80;
        double maximum = 80;
        foreach (var group in page.Groups) {
            foreach (var trace in group.Traces) {
                maximum = Math.Max(maximum, Math.Ceiling(MeasureWidth(trace.DisplayName)) + 5);
            }
        }
        return Math.Clamp(maximum, 80, 200);
    }

    public override void Render(DrawingContext context) {
        base.Render(context);
        var ws = _workspace;
        if (ws == null) return;
        if (_arrangedSize.Width != Bounds.Width || _arrangedSize.Height != Bounds.Height) { _arrangedSize = Bounds.Size; RecalculateLayout(); }
        if (_layout == null) RecalculateLayout();
        var layout = _layout;
        if (layout == null) return;

        var background = new SolidColorBrush(Color.FromRgb(Byte(ws.BackgroundR), Byte(ws.BackgroundG), Byte(ws.BackgroundB)));
        context.FillRectangle(background, new Rect(Bounds.Size));
        if (!ws.HasData) {
            DrawEmptyState(context, ws, layout);
            return;
        }

        WaveformPage? page = ws.ActivePage;
        if (page != null) {
            double plotTop = layout.Top;
            double plotBottom = Math.Max(plotTop, layout.PageHeight - layout.Bottom);
            using (context.PushClip(new Rect(0, plotTop, layout.PageWidth, plotBottom - plotTop))) {
                for (int i = 0; i < layout.Groups.Count; i++) {
                    var gl = layout.Groups[i];
                    double y = gl.Rect.Y - ws.GroupTop;
                    if (gl.Rect.Bottom - ws.GroupTop <= plotTop || y >= plotBottom) continue;
                    int groupIndex = i;
                    _ = groupIndex;
                    if (gl.Group.IsAnalog) DrawAnalogGroup(context, ws, layout, gl, i, gl.Rect.Y - ws.GroupTop);
                    else DrawDigitalGroup(context, ws, layout, gl, i, gl.Rect.Y - ws.GroupTop);
                }
            }
            DrawTimeAxis(context, ws, layout);
            DrawCursors(context, ws, layout);
            if (page.IsEmpty || page.Groups.Count == 0) DrawPageEmptyHint(context, ws, layout);
            if (_rangeDragging) DrawRangeSelection(context, ws, layout);
        }
    }

    private static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
    private static SolidColorBrush Brush(WaveformColor c) => new(Color.FromRgb(c.R, c.G, c.B));
    private static Pen Pen(WaveformColor c, double thickness = 1) => new(Brush(c), thickness);

    private static IBrush ForegroundBrush(WaveformWorkspace ws, byte alpha = 255) {
        WaveformColor c = ForegroundColor(ws);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    private static void DrawEmptyState(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout) {
        string hint = "打开 COMTRADE 录波文件开始查看波形\n\n" +
                      "点击上方“打开录波”，或把 .cfg 文件拖入窗口\n" +
                      "双击左侧通道即可添加到当前页面，滚轮 / 中键拖动可平移与缩放";
        var ft = Text(hint, ForegroundBrush(ws, 205), 14);
        ft.TextAlignment = TextAlignment.Center;
        ft.MaxTextWidth = Math.Max(240, Math.Min(720, layout.PageWidth - 40));
        context.DrawText(ft, new Point(Math.Max(20, (layout.PageWidth - ft.Width) / 2), Math.Max(60, (layout.PageHeight - ft.Height) / 2 - 20)));
    }

    private static void DrawPageEmptyHint(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout) {
        var ft = Text("当前页面没有通道 · 双击左侧通道添加，或从顶部切换回基础页面", ForegroundBrush(ws, 205), 13);
        context.DrawText(ft, new Point(layout.Left + Math.Max(8, (layout.Width - ft.Width) / 2), layout.Top + Math.Max(24, (layout.PageHeight - layout.Top - layout.Bottom - ft.Height) / 2)));
    }

    private static double MapX(WaveformWorkspace ws, WaveformCanvasLayout layout, double sample, double left, double width) {
        int span = Math.Max(1, ws.ViewEnd - ws.ViewStart);
        return left + (sample - ws.ViewStart) * width / span;
    }

    private static double ValueToY(double value, double top, double height, double range) {
        return top + height / 2.0 - value * height / (2.0 * range);
    }

    private void DrawAnalogGroup(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout, WaveformGroupLayout gl, int groupIndex, double top) {
        var group = gl.Group;
        double left = gl.Rect.X, width = gl.Rect.Width, height = gl.Rect.Height;
        double centerY = top + height / 2.0;
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(44, 54, 68)), 1);
        if (groupIndex != (ws.ActivePage?.Groups.Count ?? 0) - 1) context.DrawLine(gridPen, new Point(left, top + height), new Point(left + width, top + height));
        context.DrawLine(gridPen, new Point(left, centerY), new Point(left + width, centerY));

        double plotBottom = Math.Max(layout.Top, layout.PageHeight - layout.Bottom);
        using (context.PushClip(new Rect(left, layout.Top, width, Math.Max(0, plotBottom - layout.Top)))) {
            for (int j = 0; j < group.Traces.Count; j++) {
                var trace = group.Traces[j];
                var channel = trace.Channel;
                if (!trace.Visible || channel.AnalogData.Length == 0) continue;
                double factor = ws.GetAnalogDisplayFactor(channel);
                double range = trace.DisplayRange * factor;
                int dataEnd = Math.Min(ws.ViewEnd, channel.AnalogData.Length - 1);
                if (dataEnd < ws.ViewStart) continue;
                IReadOnlyList<WaveformEnvelopeBucket> buckets = WaveformDecimator.Build(channel.AnalogData, ws.ViewStart, dataEnd, Math.Max(1, width));
                if (buckets.Count == 0) continue;
                int visibleCount = dataEnd - ws.ViewStart + 1;
                var geometry = new StreamGeometry();
                using (var gc = geometry.Open()) {
                    if (buckets.Count == visibleCount) {
                        bool first = true;
                        foreach (var b in buckets) {
                            var p = new Point(MapX(ws, layout, b.SampleIndex, left, width), ValueToY(b.Max * factor, top, height, range));
                            if (first) { gc.BeginFigure(p, false); first = false; } else gc.LineTo(p);
                        }
                    } else {
                        bool first = true;
                        foreach (var b in buckets) {
                            double x = MapX(ws, layout, b.SampleIndex, left, width);
                            var p1 = new Point(x, ValueToY(b.Max * factor, top, height, range));
                            var p2 = new Point(x, ValueToY(b.Min * factor, top, height, range));
                            if (first) { gc.BeginFigure(p1, false); gc.LineTo(p2); first = false; }
                            else { gc.LineTo(p1); gc.LineTo(p2); }
                        }
                    }
                }
                WaveformColor traceColor = ws.ColorMode ? trace.Color : ColorToWaveform(ws, layout);
                context.DrawGeometry(null, Pen(traceColor, 1), geometry);
            }
        }

        var format = "0." + new string('0', Math.Clamp((int)Math.Round(ws.ValueDecimals), 0, 4));
        for (int j = 0; j < group.Traces.Count; j++) {
            var trace = group.Traces[j];
            var channel = trace.Channel;
            if (!trace.Visible) continue;
            var brush = Brush(ws.ColorMode ? trace.Color : ForegroundColor(ws));
            double labelY = top + height / (group.Traces.Count + 1.0) * (j + 1);
            var label = Text(trace.DisplayName, brush);
            double labelX = left - 2 - label.Width;
            context.DrawText(label, new Point(labelX, labelY - label.Height / 2));
            if (groupIndex == ws.SelectedGroupIndex && j == ws.SelectedTraceIndex) context.DrawLine(new Pen(brush, 1), new Point(labelX, labelY + label.Height / 2 + 1), new Point(left - 2, labelY + label.Height / 2 + 1));

            string valueLabel = BuildAnalogValueLabel(ws, trace, format);
            var valueText = Text(valueLabel, brush);
            context.DrawText(valueText, new Point(left + width + 2, labelY - valueText.Height / 2));
        }
    }

    private static WaveformColor ColorToWaveform(WaveformWorkspace ws, WaveformCanvasLayout layout) => ForegroundColor(ws);
    private static WaveformColor ForegroundColor(WaveformWorkspace ws) {
        // 关闭彩色显示时使用背景反色。
        return new WaveformColor((byte)(255 - Byte(ws.BackgroundR)), (byte)(255 - Byte(ws.BackgroundG)), (byte)(255 - Byte(ws.BackgroundB)));
    }

    private static string BuildAnalogValueLabel(WaveformWorkspace ws, WaveformTrace trace, string format) {
        string unit = trace.Channel.Unit;
        string suffix = string.IsNullOrWhiteSpace(unit) ? "单位/Div" : unit + "/Div";
        double factor = ws.GetAnalogDisplayFactor(trace.Channel);
        return ws.ValueDisplay switch {
            WaveformValueDisplay.CursorInstant => $"{(trace.Channel.GetAnalogValue(ws.Cursor1) * factor).ToString(format, CultureInfo.InvariantCulture)} {unit}".TrimEnd(),
            WaveformValueDisplay.PeakAbsolute => $"{(Math.Max(Math.Abs(trace.Channel.DataMin), Math.Abs(trace.Channel.DataMax)) * factor).ToString(format, CultureInfo.InvariantCulture)} {unit}".TrimEnd(),
            WaveformValueDisplay.EffectiveValue => $"{ws.CalculateRms(trace, ws.Cursor1).ToString(format, CultureInfo.InvariantCulture)} {unit}".TrimEnd(),
            _ => $"{(trace.DisplayRange * factor).ToString(format, CultureInfo.InvariantCulture)} {suffix}",
        };
    }

    private void DrawDigitalGroup(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout, WaveformGroupLayout gl, int groupIndex, double top) {
        var group = gl.Group;
        double left = gl.Rect.X, width = gl.Rect.Width, height = gl.Rect.Height;
        int count = group.Traces.Count;
        if (count == 0) return;
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(44, 54, 68)), 1);
        if (groupIndex != (ws.ActivePage?.Groups.Count ?? 0) - 1) context.DrawLine(gridPen, new Point(left, top + height), new Point(left + width, top + height));
        double rowHeight = height / (count + 1.0);
        double amplitude = rowHeight * 0.7;
        double plotBottom = Math.Max(layout.Top, layout.PageHeight - layout.Bottom);
        using (context.PushClip(new Rect(left, layout.Top, width, Math.Max(0, plotBottom - layout.Top)))) {
            for (int i = 0; i < count; i++) {
                var trace = group.Traces[i];
                if (!trace.Visible || trace.Channel.DigitalData.Length == 0) continue;
                WaveformColor color = ws.ColorMode ? trace.Color : ForegroundColor(ws);
                var brush = Brush(color);
                var pen = new Pen(brush, 1);
                double baseline = top + rowHeight * (i + 1);
                context.DrawLine(pen, new Point(left, baseline), new Point(left + width, baseline));
                DrawDigitalRuns(context, ws, layout, trace.Channel.DigitalData, brush, left, width, baseline - amplitude + 1, amplitude);
            }
        }
        for (int i = 0; i < count; i++) {
            var trace = group.Traces[i];
            if (!trace.Visible) continue;
            var brush = Brush(ws.ColorMode ? trace.Color : ForegroundColor(ws));
            double baseline = top + rowHeight * (i + 1);
            var label = Text(trace.DisplayName, brush);
            double labelX = left - 2 - label.Width;
            double labelY = baseline - label.Height / 2;
            context.DrawText(label, new Point(labelX, labelY));
            if (groupIndex == ws.SelectedGroupIndex && i == ws.SelectedTraceIndex) context.DrawLine(new Pen(brush, 1), new Point(labelX, baseline + label.Height / 2 + 1), new Point(left - 2, baseline + label.Height / 2 + 1));
        }
    }

    private static void DrawDigitalRuns(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout, int[] data, IBrush brush, double left, double width, double highTop, double highHeight) {
        int start = ws.ViewStart;
        int end = Math.Min(ws.ViewEnd, data.Length - 1);
        if (end < start) return;
        int visibleCount = end - start + 1;
        double columnWidth = width / Math.Max(1, visibleCount);
        if (visibleCount > width * 2.2) {
            int columns = Math.Max(1, (int)Math.Round(width));
            int? runStart = null;
            for (int col = 0; col < columns; col++) {
                int sample = start + (int)Math.Min(visibleCount - 1, Math.Floor((col + 0.5) * visibleCount / columns));
                bool high = data[sample] != 0;
                if (high && runStart == null) runStart = col;
                if ((!high || col == columns - 1) && runStart != null) {
                    int runEnd = high && col == columns - 1 ? col + 1 : col;
                    double x = left + runStart.Value * width / columns;
                    double w = Math.Max(1, (runEnd - runStart.Value) * width / columns);
                    context.FillRectangle(brush, new Rect(x, highTop, w, highHeight));
                    runStart = null;
                }
            }
            return;
        }
        int state = data[start] == 0 ? 0 : 1;
        int runStartSample = start;
        for (int s = start + 1; s <= end; s++) {
            int next = data[s] == 0 ? 0 : 1;
            if (next == state) continue;
            if (state == 1) {
                double x = left + (runStartSample - start) * columnWidth;
                double w = Math.Max(1, (s - runStartSample) * columnWidth);
                context.FillRectangle(brush, new Rect(x, highTop, w, highHeight));
            }
            runStartSample = s;
            state = next;
        }
        if (state == 1) {
            double x = left + (runStartSample - start) * columnWidth;
            double w = Math.Max(1, (end + 1 - runStartSample) * columnWidth);
            context.FillRectangle(brush, new Rect(x, highTop, w, highHeight));
        }
    }

    private void DrawTimeAxis(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout) {
        WaveformColor fg = ForegroundColor(ws);
        var axisPen = Pen(fg, 1);
        var frame = new Pen(Brush(fg), 1.5);
        IBrush labelBrush = ForegroundBrush(ws);
        double frameHeight = Math.Max(0, layout.PageHeight - layout.Top - layout.Bottom);
        context.DrawRectangle(null, frame, new Rect(layout.Left, layout.Top, layout.Width, frameHeight));
        double baseline = layout.PageHeight - layout.Bottom + 2;
        context.DrawLine(axisPen, new Point(layout.Left, baseline), new Point(layout.Left + layout.Width, baseline));
        for (int i = 0; i <= WaveformLayout.HorizontalDivisions; i++) {
            double x = layout.Left + layout.GridWidth * i;
            context.DrawLine(axisPen, new Point(x, baseline), new Point(x, baseline + 3));
        }
        if (ws.PrimaryDocument is not { } doc) return;
        string format = "0.00";
        for (int j = 0; j <= WaveformLayout.HorizontalDivisions; j++) {
            int sample = ws.ViewStart + j * (ws.ViewEnd - ws.ViewStart) / WaveformLayout.HorizontalDivisions;
            sample = Math.Clamp(sample, 0, Math.Max(0, doc.SampleCount - 1));
            double time = doc.TimeAt(sample);
            if (ws.TimeRelativeToCursor0) time -= ws.TimeAt(ws.Cursor0);
            if (ws.TimeUnit == "s") time /= 1000.0;
            string labelText = time.ToString(format, CultureInfo.InvariantCulture);
            var ft = Text(labelText, labelBrush);
            double x = layout.Left + layout.GridWidth * j;
            context.DrawText(ft, new Point(x - ft.Width, layout.PageHeight - layout.Bottom + 5));
        }
        var unitText = Text(" " + ws.TimeUnit, labelBrush);
        context.DrawText(unitText, new Point(layout.Left + layout.Width, layout.PageHeight - layout.Bottom + 5));
    }

    private void DrawCursors(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout) {
        double top = layout.Top;
        double bottom = Math.Max(top, layout.PageHeight - layout.Bottom);
        if (ws.ViewEnd <= ws.ViewStart) return;
        double x0 = MapX(ws, layout, ws.Cursor0, layout.Left, layout.Width);
        double x1 = MapX(ws, layout, ws.Cursor1, layout.Left, layout.Width);
        if (x0 > layout.Left - 0.5 && x0 < layout.Left + layout.Width + 0.5) context.DrawLine(Pen(WaveformColor.Cursor0, 1), new Point(x0, top), new Point(x0, bottom));
        if (x1 > layout.Left - 0.5 && x1 < layout.Left + layout.Width + 0.5) context.DrawLine(Pen(WaveformColor.Cursor1, 1), new Point(x1, top), new Point(x1, bottom));

        // 参考应用在时标下方用一个周波的半周期/整周期标记：红线段 + 蓝线段。
        if (ws.PrimaryDocument is { } doc) {
            int cycle = doc.SamplesPerCycle(ws.Cursor1);
            double halfX = MapX(ws, layout, ws.Cursor1 - cycle / 2.0, layout.Left, layout.Width);
            double fullX = MapX(ws, layout, ws.Cursor1 - cycle, layout.Left, layout.Width);
            double markerY = layout.PageHeight - layout.Bottom + 1;
            using (context.PushClip(new Rect(layout.Left, layout.PageHeight - layout.Bottom, layout.Width, layout.Bottom))) {
                context.DrawLine(new Pen(new SolidColorBrush(Colors.Red), 3), new Point(x1, markerY), new Point(halfX, markerY));
                context.DrawLine(new Pen(new SolidColorBrush(Colors.Blue), 3), new Point(halfX, markerY), new Point(fullX, markerY));
            }
        }
    }

    private void DrawRangeSelection(DrawingContext context, WaveformWorkspace ws, WaveformCanvasLayout layout) {
        double x1 = MapX(ws, layout, _rangeStart, layout.Left, layout.Width);
        double x2 = MapX(ws, layout, _rangeCurrent, layout.Left, layout.Width);
        double left = Math.Clamp(Math.Min(x1, x2), layout.Left, layout.Left + layout.Width);
        double right = Math.Clamp(Math.Max(x1, x2), layout.Left, layout.Left + layout.Width);
        double top = layout.Top;
        double height = Math.Max(0, layout.PageHeight - layout.Bottom - layout.Top);
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(55, 80, 170, 255)), new Rect(left, top, right - left, height));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(230, 140, 210, 255)), 1);
        context.DrawLine(pen, new Point(left, top), new Point(left, top + height));
        context.DrawLine(pen, new Point(right, top), new Point(right, top + height));
        var ft = Text($"区间: {Math.Abs(_rangeCurrent - _rangeStart) + 1} 点 · {WaveformWorkspace.FormatTimeDelta(Math.Abs(ws.TimeAt(_rangeCurrent) - ws.TimeAt(_rangeStart)))}", WhiteBrush, 12);
        double labelX = Math.Clamp((left + right) / 2 - ft.Width / 2, layout.Left + 4, layout.Left + Math.Max(4, layout.Width - ft.Width - 4));
        context.DrawText(ft, new Point(labelX, top + 4));
    }

    private Point ClampToPlot(Point p, WaveformCanvasLayout layout) =>
        new(Math.Clamp(p.X, layout.Left, layout.Left + layout.Width), p.Y);

    private bool SelectTraceAt(Point point, WaveformCanvasLayout layout, WaveformWorkspace ws) {
        if (ws.ActivePage is not { } page) return false;
        double py = point.Y + ws.GroupTop;
        for (int g = 0; g < layout.Groups.Count; g++) {
            var gl = layout.Groups[g];
            if (py < gl.Rect.Y || py > gl.Rect.Bottom) continue;
            int count = gl.Group.Traces.Count;
            if (count == 0) return false;
            if (!gl.Group.IsAnalog) {
                double row = gl.Rect.Height / (count + 1.0);
                int idx = Math.Clamp((int)((py - gl.Rect.Y) / row), 0, count - 1);
                ws.SelectTrace(g, idx);
                return true;
            }
            double band = gl.Rect.Height / (count + 1.0);
            int analogIndex = Math.Clamp((int)Math.Round((py - gl.Rect.Y) / band) - 1, 0, count - 1);
            ws.SelectTrace(g, analogIndex);
            return true;
        }
        return false;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        var ws = _workspace;
        var layout = CurrentLayout;
        if (ws == null || layout == null || !ws.HasData) return;
        Focus();
        Point p = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        _lastPointer = p;
        if (props.IsMiddleButtonPressed) {
            _panning = true;
            Cursor = new Cursor(StandardCursorType.Hand);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        if (p.X < layout.Left || p.X > layout.Left + layout.Width) {
            if (p.Y >= layout.Top && p.Y <= layout.PageHeight - layout.Bottom) {
                SelectTraceAt(p, layout, ws);
                e.Handled = true;
            }
            return;
        }
        int sample = ws.SampleAtPixel(p.X, layout.Left, layout.Width);
        if (e.ClickCount == 2) {
            ws.SetCursor0(sample);
            _draggingCursor1 = false;
            _rangeDragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }
        SelectTraceAt(p, layout, ws);
        bool rangeMode = ws.RangeSelectMode || (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (rangeMode) {
            _rangeDragging = true;
            _rangeStart = _rangeCurrent = sample;
            Cursor = new Cursor(StandardCursorType.SizeWestEast);
        } else {
            _draggingCursor1 = true;
            ws.BeginCursorDrag();
            ws.DragCursor1(sample);
        }
        e.Pointer.Capture(this);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        var ws = _workspace; var layout = CurrentLayout;
        if (ws == null || layout == null) return;
        Point p = e.GetPosition(this);
        if (_panning) {
            double dx = p.X - _lastPointer.X;
            double dy = p.Y - _lastPointer.Y;
            _lastPointer = p;
            ws.PanXByPixels(dx, Math.Max(1, layout.Width));
            double maxScroll = Math.Max(0, layout.ContentHeight - layout.PageHeight);
            ws.PanYByPixels(-dy, maxScroll);
            return;
        }
        if (_draggingCursor1) {
            var c = ClampToPlot(p, layout);
            ws.DragCursor1(ws.SampleAtPixel(c.X, layout.Left, layout.Width));
            return;
        }
        if (_rangeDragging) {
            var c = ClampToPlot(p, layout);
            _rangeCurrent = ws.SampleAtPixel(c.X, layout.Left, layout.Width);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        bool wasRange = _rangeDragging;
        int rangeStart = _rangeStart, rangeEnd = _rangeCurrent;
        _panning = false;
        _draggingCursor1 = false;
        _rangeDragging = false;
        e.Pointer.Capture(null);
        Cursor = new Cursor(StandardCursorType.Cross);
        if (_workspace is { } ws) {
            ws.EndCursorDrag();
            if (wasRange && Math.Abs(rangeEnd - rangeStart) >= 2) {
                ws.ZoomToRange(Math.Min(rangeStart, rangeEnd), Math.Max(rangeStart, rangeEnd));
            }
        }
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) {
        base.OnPointerWheelChanged(e);
        var ws = _workspace; var layout = CurrentLayout;
        if (ws == null || layout == null || !ws.HasData) return;
        if ((e.KeyModifiers & KeyModifiers.Control) != 0) {
            int sample = ws.SampleAtPixel(e.GetPosition(this).X, layout.Left, layout.Width);
            if (e.Delta.Y > 0) { ws.ZoomX(1.25, sample); } else if (e.Delta.Y < 0) { ws.ZoomX(0.8, sample); }
            e.Handled = true;
            return;
        }
        double maxScroll = Math.Max(0, layout.ContentHeight - layout.PageHeight);
        double delta = e.Delta.Y;
        if (Math.Abs(delta) < 0.001) return;
        if (maxScroll <= 0.5) {
            int step = Math.Max(1, Math.Abs(ws.ViewEnd - ws.ViewStart) / 5);
            ws.PanXBySamples(delta > 0 ? -step : step);
        } else {
            ws.SetGroupTop(ws.GroupTop - delta * Math.Min(maxScroll, Math.Max(36, layout.PageHeight * 0.12)), maxScroll);
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        var ws = _workspace; var layout = CurrentLayout;
        if (ws == null || layout == null) return;
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        if (ctrl && e.Key == Key.D) { ws.AdjustPageYZoom(1); e.Handled = true; return; }
        if (ctrl && e.Key == Key.S) { ws.AdjustPageYZoom(-1); e.Handled = true; return; }
        if (ctrl && e.Key == Key.A) { ws.ResetPageYZoom(); e.Handled = true; return; }
        switch (e.Key) {
            case Key.Home: ws.FitAll(); e.Handled = true; break;
            case Key.End: ws.ZoomToExpandedCycle(); e.Handled = true; break;
            case Key.PageUp: ws.ZoomOut(); e.Handled = true; break;
            case Key.PageDown: ws.ZoomIn(); e.Handled = true; break;
            case Key.F2: ws.SetCursor0(ws.Cursor1); e.Handled = true; break;
            case Key.Delete: ws.RemoveSelectedTrace(); e.Handled = true; break;
            case Key.Left:
            case Key.Right: {
                int direction = e.Key == Key.Left ? -1 : 1;
                int step = shift ? 1 : ctrl ? (ws.PrimaryDocument?.SamplesPerCycle(ws.Cursor1) ?? 1) : Math.Max(1, (int)Math.Round((ws.ViewEnd - ws.ViewStart) / Math.Max(1, layout.Width)));
                ws.MoveCursor1By(direction * step);
                e.Handled = true;
                break;
            }
        }
    }

    protected override void OnKeyUp(KeyEventArgs e) {
        base.OnKeyUp(e);
        if (e.Key is Key.Left or Key.Right) _workspace?.EndCursorDrag();
    }

    public RenderTargetBitmap CaptureBitmap() {
        int width = Math.Max(1, (int)Math.Ceiling(Bounds.Width));
        int height = Math.Max(1, (int)Math.Ceiling(Bounds.Height));
        var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        bitmap.Render(this);
        return bitmap;
    }

    public byte[] CapturePng() {
        using var bitmap = CaptureBitmap();
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }

    public async Task SavePngAsync(string path) {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("图片保存路径为空。", nameof(path));
        byte[] data = CapturePng();
        await File.WriteAllBytesAsync(path, data);
    }
}
