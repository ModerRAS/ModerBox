using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using ModerBox.Comtrade.WaveformViewer;
using ModerBox.ViewModels;

namespace ModerBox.Views.Dialogs;

public partial class WaveformHarmonicWindow : Window {
    private WaveformHarmonicReport? _report;
    private HarmonicChannelItem? _selected;

    public WaveformHarmonicWindow() {
        InitializeComponent();
    }

    public WaveformHarmonicWindow(WaveformHarmonicReport report) : this() {
        ShowReport(report);
    }

    public void ShowReport(WaveformHarmonicReport report) {
        _report = report;
        SubtitleText.Text = $"{report.FileName} · 全录波扫描，逐通道、逐次数取最大有效值（RMS）";
        ModeBadgeText.Text = report.UsesPrimaryValues ? "一次值显示" : "二次值显示";
        ChannelCountText.Text = $"共 {report.Channels.Count} 个模拟量通道";
        var items = report.Channels.Select(c => new HarmonicChannelItem(c)).ToList();
        ChannelList.ItemsSource = items;
        if (items.Count > 0) {
            ChannelList.SelectedIndex = 0;
        } else {
            ShowEmpty();
        }
    }

    private void OnChannelSelectionChanged(object? sender, SelectionChangedEventArgs e) {
        if (ChannelList.SelectedItem is HarmonicChannelItem item) ShowChannel(item);
    }

    private void ShowEmpty() {
        _selected = null;
        SelectedChannelTitle.Text = "无模拟量通道";
        SelectedChannelRatioText.Text = "—";
        SelectedChannelMeta.Text = "当前录波没有可分析的模拟量通道。";
        HarmonicRows.ItemsSource = null;
        MethodNote.Text = string.Empty;
    }

    private void ShowChannel(HarmonicChannelItem item) {
        _selected = item;
        var result = item.Result;
        var channel = result.Channel;
        SelectedChannelTitle.Text = result.ChannelName;
        string unit = string.IsNullOrWhiteSpace(result.Unit) ? "未标注单位" : result.Unit;
        SelectedChannelMeta.Text = $"单位 {unit} · 通道 #{channel.Index + 1} · 原始通道名 {channel.OriginalName}";
        if (_report?.UsesPrimaryValues == true) {
            if (!channel.IsSecondaryValue) SelectedChannelRatioText.Text = "一次值 · 原文件 P 标识";
            else if (Math.Abs(result.ScaleFactor - 1) <= 1e-12) SelectedChannelRatioText.Text = "一次值 · 变比 ×1";
            else SelectedChannelRatioText.Text = $"一次值 · ×{result.ScaleFactor.ToString("G6", CultureInfo.InvariantCulture)}";
        } else {
            SelectedChannelRatioText.Text = channel.IsSecondaryValue ? "二次值 · 原始采样" : "原始值 · P 标识";
        }
        double fundamental = result.Orders.FirstOrDefault(o => o.Order == 1)?.Rms ?? 0;
        HarmonicRows.ItemsSource = result.Orders.Select(order => new HarmonicOrderRow {
            Order = order.Order,
            Rms = order.Rms,
            FundamentalRms = fundamental,
            Unit = result.Unit,
        }).ToList();
        MethodNote.Text = _report?.UsesPrimaryValues == true
            ? "复用项目现有谐波计算：逐次取全录波最大有效值（RMS），已按各通道一次 / 二次变比换算；仅改变显示口径，原始录波未修改。"
            : "复用项目现有谐波计算：逐次取全录波最大有效值（RMS），当前为原始采样口径。切换到顶部“一次值”后重新分析即可按变比换算。";
    }

    private void OnCloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
}
