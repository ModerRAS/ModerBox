using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.Controls;

/// <summary>Modern dark timeline navigator: step buttons, draggable viewport handles and a middle pan grip.</summary>
public class WaveformOverviewBar : Control {
    private static readonly IBrush SurfaceBrush = new SolidColorBrush(Color.FromRgb(11, 16, 24));
    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromRgb(30, 39, 52));
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.FromRgb(30, 64, 108));
    private static readonly IBrush HandleBrush = new SolidColorBrush(Color.FromRgb(96, 165, 250));
    private static readonly IBrush GripBrush = new SolidColorBrush(Color.FromRgb(147, 197, 253));
    private static readonly IBrush ChevronBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
    private static readonly IBrush DisabledChevronBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105));

    private WaveformWorkspace? _workspace;
    private string? _dragMode;
    private double _dragStartX;
    private int _dragStartView;
    private int _dragEndView;
    private const double ButtonWidth = 16;
    private const double HandleWidth = 14;

    public WaveformOverviewBar() {
        Height = 20;
        MinHeight = 20;
        ClipToBounds = true;
    }

    public WaveformWorkspace? Workspace {
        get => _workspace;
        set {
            if (ReferenceEquals(_workspace, value)) return;
            if (_workspace != null) _workspace.Changed -= OnWorkspaceChanged;
            _workspace = value;
            if (_workspace != null) _workspace.Changed += OnWorkspaceChanged;
            InvalidateVisual();
        }
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e) => InvalidateVisual();

    private (double leftHandle, double rightHandle, double trackLeft, double trackRight) Geometry(out WaveformWorkspace? ws) {
        ws = _workspace;
        double w = Math.Max(80, Bounds.Width);
        double trackLeft = ButtonWidth;
        double trackRight = w - ButtonWidth;
        double span = Math.Max(1, ws?.LastSampleIndex ?? 1);
        double left = trackLeft + Math.Clamp((ws?.ViewStart ?? 0) / span, 0, 1) * (trackRight - trackLeft);
        double right = trackLeft + Math.Clamp((ws?.ViewEnd ?? 1) / span, 0, 1) * (trackRight - trackLeft);
        return (left, right, trackLeft, trackRight);
    }

    public override void Render(DrawingContext context) {
        base.Render(context);
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        context.FillRectangle(SurfaceBrush, new Rect(0, 0, w, h));
        var ws = _workspace;
        bool enabled = ws is { HasData: true };
        DrawChevron(context, ButtonWidth / 2, h / 2, true, enabled);
        DrawChevron(context, w - ButtonWidth / 2, h / 2, false, enabled);
        if (!enabled) return;
        var (left, right, trackLeft, trackRight) = Geometry(out _);
        double lx = Math.Clamp(left - HandleWidth / 2, trackLeft + ButtonWidth, trackRight - ButtonWidth - HandleWidth);
        double rx = Math.Clamp(right - HandleWidth / 2, trackLeft + ButtonWidth + HandleWidth, trackRight - ButtonWidth);
        if (rx < lx + HandleWidth) rx = lx + HandleWidth;
        double midLeft = lx + HandleWidth;
        double midRight = rx;
        double cy = h / 2;
        context.DrawLine(new Pen(TrackBrush, 4), new Point(trackLeft, cy), new Point(Math.Max(trackLeft, trackRight), cy));
        context.DrawLine(new Pen(SelectionBrush, 4), new Point(lx + HandleWidth / 2, cy), new Point(Math.Max(lx + HandleWidth / 2, rx + HandleWidth / 2), cy));
        if (midRight - midLeft > 24) {
            double mid = (midLeft + midRight) / 2;
            for (int i = -1; i <= 1; i++) context.FillRectangle(GripBrush, new Rect(mid + i * 4 - 1, cy - 1, 2, 2));
        }
        context.DrawLine(new Pen(HandleBrush, 3), new Point(lx + HandleWidth / 2, 3), new Point(lx + HandleWidth / 2, h - 3));
        context.DrawLine(new Pen(HandleBrush, 3), new Point(rx + HandleWidth / 2, 3), new Point(rx + HandleWidth / 2, h - 3));
    }

    private static void DrawChevron(DrawingContext context, double centerX, double centerY, bool left, bool enabled) {
        var pen = new Pen(enabled ? ChevronBrush : DisabledChevronBrush, 1.7);
        double dir = left ? 1 : -1;
        context.DrawLine(pen, new Point(centerX + dir * 2.5, centerY - 4), new Point(centerX - dir * 2.5, centerY));
        context.DrawLine(pen, new Point(centerX - dir * 2.5, centerY), new Point(centerX + dir * 2.5, centerY + 4));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        var ws = _workspace;
        if (ws == null || !ws.HasData) return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        double x = point.Position.X;
        double w = Bounds.Width, h = Bounds.Height;
        Focus();
        if (x <= ButtonWidth) {
            int step = Math.Max(1, (ws.ViewEnd - ws.ViewStart) / 8);
            ws.PanXBySamples(-step);
            return;
        }
        if (x >= w - ButtonWidth) {
            int step = Math.Max(1, (ws.ViewEnd - ws.ViewStart) / 8);
            ws.PanXBySamples(step);
            return;
        }
        var (left, right, trackLeft, trackRight) = Geometry(out _);
        double lx = Math.Clamp(left - HandleWidth / 2, trackLeft + ButtonWidth, trackRight - ButtonWidth - HandleWidth);
        double rx = Math.Clamp(right - HandleWidth / 2, trackLeft + ButtonWidth + HandleWidth, trackRight - ButtonWidth);
        if (rx < lx + HandleWidth) rx = lx + HandleWidth;
        _dragStartX = x;
        _dragStartView = ws.ViewStart;
        _dragEndView = ws.ViewEnd;
        if (x >= lx && x <= lx + HandleWidth) _dragMode = "left";
        else if (x >= rx && x <= rx + HandleWidth) _dragMode = "right";
        else if (x > lx + HandleWidth && x < rx) _dragMode = "move";
        else _dragMode = null;
        if (_dragMode != null) e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        var ws = _workspace;
        if (ws == null || !ws.HasData || _dragMode == null) return;
        double w = Bounds.Width;
        if (w <= 0) return;
        var (_, _, trackLeft, trackRight) = Geometry(out _);
        double x = Math.Clamp(e.GetPosition(this).X, trackLeft, trackRight);
        double fraction = (x - trackLeft) / Math.Max(1, trackRight - trackLeft);
        int sample = (int)Math.Round(fraction * ws.LastSampleIndex);
        if (_dragMode == "left") {
            int maxStart = Math.Max(0, ws.ViewEnd - 1);
            ws.SetViewport(Math.Clamp(sample, 0, maxStart), ws.ViewEnd);
        } else if (_dragMode == "right") {
            ws.SetViewport(ws.ViewStart, Math.Clamp(sample, ws.ViewStart + 1, ws.LastSampleIndex));
        } else if (_dragMode == "move") {
            int span = _dragEndView - _dragStartView;
            int delta = (int)Math.Round((e.GetPosition(this).X - _dragStartX) / Math.Max(1, trackRight - trackLeft) * ws.LastSampleIndex);
            int start = Math.Clamp(_dragStartView + delta, 0, Math.Max(0, ws.LastSampleIndex - span));
            ws.SetViewport(start, start + span);
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (_dragMode != null) {
            _dragMode = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }
}
