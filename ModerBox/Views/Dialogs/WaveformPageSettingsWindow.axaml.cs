using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ModerBox.Comtrade.WaveformViewer;

namespace ModerBox.Views.Dialogs;

public sealed class WaveformPageSettingsResult {
    public WaveformColor Background { get; init; }
    public bool ColorMode { get; init; }
    public WaveformValueDisplay ValueDisplay { get; init; }
    public string TimeUnit { get; init; } = "ms";
    public int Decimals { get; init; } = 2;
    public bool RelativeToCursor0 { get; init; }
}

public partial class WaveformPageSettingsWindow : Window {
    private readonly record struct ColorChoice(string Name, string Hex);
    private readonly List<ColorChoice> _colors = new() {
        new("黑色（参考软件默认）", "#000000"), new("深灰", "#1E1E1E"), new("深藏青", "#001B33"),
        new("深蓝灰", "#0B1F3A"), new("墨绿", "#002B1E"), new("紫色", "#1A0B2E"), new("白色（打印预览）", "#FFFFFF"),
    };
    private bool _loading = true;
    private string _customHex = "";

    public WaveformPageSettingsResult? Result { get; private set; }

    public WaveformPageSettingsWindow() : this(new WaveformWorkspace()) { }

    public WaveformPageSettingsWindow(WaveformWorkspace workspace) {
        InitializeComponent();
        BackgroundBox.ItemsSource = _colors.ConvertAll(c => c.Name);
        ValueDisplayBox.ItemsSource = new[] { "量程（单位/Div，参考默认）", "游标 X1 处的瞬时值", "峰值绝对值", "全周波有效值（RMS）" };
        TimeUnitBox.ItemsSource = new[] { "ms（毫秒）", "s（秒）" };
        DecimalsBox.ItemsSource = new[] { "0 位小数", "1 位小数", "2 位小数（默认）", "3 位小数", "4 位小数" };
        WaveformColor bg = new((byte)Math.Round(workspace.BackgroundR), (byte)Math.Round(workspace.BackgroundG), (byte)Math.Round(workspace.BackgroundB));
        string currentHex = bg.Hex;
        int idx = _colors.FindIndex(c => string.Equals(c.Hex, currentHex, StringComparison.OrdinalIgnoreCase));
        BackgroundBox.SelectedIndex = idx >= 0 ? idx : 0;
        if (idx < 0) CustomColorBox.Text = currentHex;
        ColorModeBox.IsChecked = workspace.ColorMode;
        ValueDisplayBox.SelectedIndex = (int)workspace.ValueDisplay;
        TimeUnitBox.SelectedIndex = workspace.TimeUnit == "s" ? 1 : 0;
        DecimalsBox.SelectedIndex = Math.Clamp((int)Math.Round(workspace.ValueDecimals), 0, 4);
        RelativeTimeBox.IsChecked = workspace.TimeRelativeToCursor0;
        BackgroundBox.SelectionChanged += (_, _) => { if (!_loading) CustomColorBox.Text = ""; };
        _loading = false;
    }

    private void OnCustomColorChanged(object? sender, TextChangedEventArgs e) {
        if (_loading) return;
        string text = CustomColorBox.Text?.Trim() ?? "";
        if (text.Length == 0) { _customHex = ""; return; }
        if (!text.StartsWith("#")) text = "#" + text;
        _customHex = TryParseHex(text, out _) ? text.ToUpperInvariant() : "";
    }

    private static bool TryParseHex(string? text, out WaveformColor color) {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string hex = text.Trim();
        if (hex.StartsWith("#", StringComparison.Ordinal)) hex = hex[1..];
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) return false;
        color = WaveformColor.FromHex(hex, new WaveformColor(0, 0, 0));
        return true;
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) {
        WaveformColor bg;
        if (_customHex.Length == 7 && TryParseHex(_customHex, out var custom)) bg = custom;
        else {
            int idx = Math.Clamp(BackgroundBox.SelectedIndex, 0, _colors.Count - 1);
            bg = WaveformColor.FromHex(_colors[idx].Hex, new WaveformColor(0, 0, 0));
        }
        Result = new WaveformPageSettingsResult {
            Background = bg,
            ColorMode = ColorModeBox.IsChecked == true,
            ValueDisplay = (WaveformValueDisplay)Math.Clamp(ValueDisplayBox.SelectedIndex, 0, 3),
            TimeUnit = TimeUnitBox.SelectedIndex == 1 ? "s" : "ms",
            Decimals = Math.Clamp(DecimalsBox.SelectedIndex, 0, 4),
            RelativeToCursor0 = RelativeTimeBox.IsChecked == true,
        };
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}