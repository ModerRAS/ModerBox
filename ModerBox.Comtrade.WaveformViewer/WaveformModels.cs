namespace ModerBox.Comtrade.WaveformViewer;

public sealed class WaveformTrace {
    public Guid Id { get; } = Guid.NewGuid();
    public WaveformChannel Channel { get; init; } = null!;
    public WaveformColor Color { get; set; }
    public double Scale { get; set; } = 100;
    public double Zoom { get; set; } = 1;
    public bool Visible { get; set; } = true;
    public double DisplayRange => Math.Max(1e-12, Scale / Math.Max(1e-9, Zoom));
    public string DisplayName => string.IsNullOrWhiteSpace(Channel.Name) ? Channel.OriginalName : Channel.Name;
}

public sealed class WaveformGroup {
    public Guid Id { get; } = Guid.NewGuid();
    public bool IsAnalog { get; init; }
    public List<WaveformTrace> Traces { get; } = new();
}

public sealed class WaveformPage {
    public string Name { get; set; } = "基础页面";
    public int YZoom { get; set; } = 1;
    public List<WaveformGroup> Groups { get; } = new();
    public bool IsEmpty => Groups.All(g => g.Traces.Count == 0);
}

public enum WaveformValueDisplay {
    RangePerDivision = 0,
    CursorInstant = 1,
    PeakAbsolute = 2,
    EffectiveValue = 3,
}

public readonly record struct ViewerRect(double X, double Y, double Width, double Height) {
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Contains(double px, double py) => px >= X && px <= Right && py >= Y && py <= Bottom;
}

public sealed class WaveformGroupLayout {
    public required WaveformGroup Group { get; init; }
    public required ViewerRect Rect { get; init; }
    public ViewerRect GraphRect => Rect;
}

public sealed class WaveformCanvasLayout {
    public double Left { get; init; }
    public double Right { get; init; }
    public double Top { get; init; }
    public double Bottom { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public double PageWidth { get; init; }
    public double PageHeight { get; init; }
    public double GridWidth { get; init; }
    public double GridHeight { get; init; }
    public double ContentHeight { get; init; }
    public double DigitalRowHeight { get; init; }
    public IReadOnlyList<WaveformGroupLayout> Groups { get; init; } = Array.Empty<WaveformGroupLayout>();
    public ViewerRect PlotRect => new(Left, Top, Width, Math.Max(0, PageHeight - Top - Bottom));
}

/// <summary>按参考 ACgraph 的布局规则计算每个模拟量/状态量分组的位置和高度。</summary>
public static class WaveformLayout {
    public const double TopMargin = 10;
    public const int HorizontalDivisions = 10;
    public const double DigitalHeight = 15;
    public const double AnalogHeight = 15;
    public const double FontLineHeight = 15;
    public const double BottomMargin = 25;
    public const double RightMargin = 80;

    public static WaveformCanvasLayout Calculate(WaveformPage? page, double pageWidth, double pageHeight, double leftWidth, double digitalHeight = DigitalHeight, double analogHeight = AnalogHeight, double bottom = BottomMargin, double top = TopMargin, double right = RightMargin) {
        pageWidth = Math.Max(0, pageWidth);
        pageHeight = Math.Max(0, pageHeight);
        leftWidth = Math.Clamp(leftWidth, 80, Math.Max(80, pageWidth * 0.45));
        right = Math.Max(0, Math.Min(right, pageWidth));
        double width = Math.Max(0, pageWidth - leftWidth - right);
        if (page == null) return new WaveformCanvasLayout { Left = leftWidth, Right = right, Top = top, Bottom = bottom, Width = width, Height = 0, PageWidth = pageWidth, PageHeight = pageHeight, GridWidth = width / HorizontalDivisions, ContentHeight = top + bottom, DigitalRowHeight = digitalHeight };

        int yZoom = Math.Clamp(page.YZoom, 1, 10);
        double baseAnalogHeight = analogHeight * yZoom * 2;
        double digitalTotal = 0;
        int analogGroups = 0;
        foreach (var group in page.Groups) {
            if (group.IsAnalog) { analogGroups++; }
            else { digitalTotal += digitalHeight * (group.Traces.Count + 1); }
        }
        double contentHeight = top + bottom + analogGroups * baseAnalogHeight + digitalTotal;
        double analogLayoutHeight = baseAnalogHeight;
        if (contentHeight < pageHeight && analogGroups > 0) {
            analogLayoutHeight = (pageHeight - digitalTotal - top - bottom) / analogGroups;
            contentHeight = pageHeight;
        }
        double cursorY = top;
        var rects = new List<WaveformGroupLayout>(page.Groups.Count);
        foreach (var group in page.Groups) {
            double height = group.IsAnalog ? analogLayoutHeight : digitalHeight * (group.Traces.Count + 1);
            rects.Add(new WaveformGroupLayout { Group = group, Rect = new ViewerRect(leftWidth, cursorY, width, height) });
            cursorY += height;
        }
        return new WaveformCanvasLayout {
            Left = leftWidth, Right = right, Top = top, Bottom = bottom, Width = width, Height = analogLayoutHeight,
            PageWidth = pageWidth, PageHeight = pageHeight, GridWidth = width / HorizontalDivisions,
            GridHeight = analogLayoutHeight / 2.0, ContentHeight = contentHeight, DigitalRowHeight = digitalHeight, Groups = rects,
        };
    }

    public static int VisibleStart(WaveformCanvasLayout layout) => (int)Math.Floor(layout.Top);
    public static int VisibleEnd(WaveformCanvasLayout layout) => (int)Math.Ceiling(Math.Max(layout.PageHeight - layout.Bottom, layout.Top));
}

public readonly record struct WaveformEnvelopeBucket(int SampleIndex, double Min, double Max, double XFraction);

/// <summary>波形绘制时的等像素宽度 min/max 降采样，保留尖峰且避免密集采样拖慢缩放。</summary>
public static class WaveformDecimator {
    public static IReadOnlyList<WaveformEnvelopeBucket> Build(double[] data, int start, int end, double pixelWidth) {
        if (data.Length == 0) return Array.Empty<WaveformEnvelopeBucket>();
        start = Math.Clamp(start, 0, data.Length - 1);
        end = Math.Clamp(end, start, data.Length - 1);
        int columns = Math.Max(1, (int)Math.Round(pixelWidth));
        int visibleCount = end - start + 1;
        if (visibleCount <= columns * 2) {
            var points = new List<WaveformEnvelopeBucket>(visibleCount);
            double denominator = Math.Max(1, visibleCount - 1);
            for (int i = 0; i < visibleCount; i++) {
                double v = data[start + i];
                if (!double.IsFinite(v)) v = 0;
                points.Add(new WaveformEnvelopeBucket(start + i, v, v, visibleCount == 1 ? 0 : i / denominator));
            }
            return points;
        }

        columns = Math.Clamp(columns, 1, 8192);
        var result = new WaveformEnvelopeBucket[columns];
        for (int col = 0; col < columns; col++) {
            int from = start + (int)Math.Floor(col * (double)visibleCount / columns);
            int to = start + (int)Math.Ceiling((col + 1) * (double)visibleCount / columns) - 1;
            to = Math.Clamp(to, from, end);
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int s = from; s <= to; s++) {
                double v = data[s];
                if (!double.IsFinite(v)) continue;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            if (!double.IsFinite(min)) { min = 0; max = 0; }
            result[col] = new WaveformEnvelopeBucket(from, min, max, columns == 1 ? 0 : (double)col / columns);
        }
        return result;
    }
}