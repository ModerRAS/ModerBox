using ModerBox.Common;
using System.Text.Json;
using SkiaSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ModerBox.Comtrade.FilterWaveform {
    /// <summary>
    /// 提供解析交流滤波器COMTRADE文件的功能。
    /// </summary>
    public class ACFilterParser {
        /// <summary>
        /// 获取包含COMTRADE文件的目录路径。
        /// </summary>
        public string ACFilterPath { get; init; }
        /// <summary>
        /// 获取或设置从JSON配置文件加载的交流滤波器配置列表。
        /// </summary>
        public List<ACFilter> ACFilterData { get; set; } = new();

        private readonly Dictionary<string, ACFilter> _filtersByPhaseASwitchClose = new(StringComparer.Ordinal);
        /// <summary>
        /// 获取或设置所有待处理的COMTRADE配置文件（.cfg）的路径列表。
        /// </summary>
        public List<string> AllDataPath { get; set; }
        /// <summary>
        /// 获取或设置是否使用滑动窗口算法。
        /// </summary>
        public bool UseSlidingWindowAlgorithm { get; set; }
        /// <summary>
        /// IO 读取线程数（上限 CPU 核数，至少 1）。
        /// </summary>
        public int IoWorkerCount { get; }
        /// <summary>
        /// 计算/绘图线程数（上限 CPU 核数，至少 1）。
        /// </summary>
        public int ProcessWorkerCount { get; }
        /// <summary>
        /// 获取待处理文件的总数。
        /// </summary>
        public int Count { get => AllDataPath.Count; }
        /// <summary>
        /// 初始化 <see cref="ACFilterParser"/> 类的新实例。
        /// </summary>
        /// <param name="aCFilterPath">包含COMTRADE文件的目录路径。</param>
        /// <param name="useSlidingWindowAlgorithm">是否使用滑动窗口算法。如果为 true，则使用基于标准差的新算法；否则使用基于阈值的旧算法。</param>
        /// <param name="ioWorkerCount">自定义 IO 读取线程数（可选）。</param>
        /// <param name="processWorkerCount">自定义计算/绘图线程数（可选）。</param>
        public ACFilterParser(
            string aCFilterPath,
            bool useSlidingWindowAlgorithm = false,
            int? ioWorkerCount = null,
            int? processWorkerCount = null,
            IEnumerable<string>? initialCfgPaths = null) {
            ACFilterPath = aCFilterPath;
            AllDataPath = initialCfgPaths?.ToList()
                ?? ACFilterPath
                    .GetAllFiles()
                    .FilterCfgFiles();
            UseSlidingWindowAlgorithm = useSlidingWindowAlgorithm;
            IoWorkerCount = NormalizeWorkerCount(ioWorkerCount, 4);
            ProcessWorkerCount = NormalizeWorkerCount(processWorkerCount, 6);
            ACFilterData = new List<ACFilter>();
        }

        private static int NormalizeWorkerCount(int? value, int defaultMax) {
            var cpu = Math.Max(1, Environment.ProcessorCount);
            if (value.HasValue && value.Value > 0) {
                return Math.Min(value.Value, cpu);
            }
            return Math.Min(defaultMax, cpu);
        }
        /// <summary>
        /// 从嵌入的 "ACFilterData.json" 资源中异步加载滤波器配置数据。
        /// </summary>
        public async Task GetFilterData() {
            var dataJson = await File.ReadAllTextAsync(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ACFilterData.json"));
            ACFilterData = JsonSerializer.Deserialize(dataJson, ACFilterDataJsonContext.Default.ListACFilter) ?? new List<ACFilter>();

            _filtersByPhaseASwitchClose.Clear();
            foreach (var f in ACFilterData) {
                if (!string.IsNullOrWhiteSpace(f.PhaseASwitchClose)) {
                    _filtersByPhaseASwitchClose.TryAdd(ChannelNameMatcher.Normalize(f.PhaseASwitchClose), f);
                }
            }
        }
        
        /// <summary>
        /// 异步解析指定路径下的所有COMTRADE文件。
        /// </summary>
        /// <param name="Notify">一个回调操作，用于在处理每个文件后通知进度。</param>
        /// <param name="onResultReady">可选回调，在单个结果生成后立即调用（可用于流式写图像以降低内存）。</param>
        /// <param name="clearSignalPictureAfterCallback">如果为 true，在回调后清除 <see cref="ACFilterSheetSpec.SignalPicture"/> 的引用，以便尽早释放图像内存。</param>
        /// <param name="collectResults">如果为 true，将结果收集并返回；为 false 时不在内存中保留结果（适合写入DB后再导出）。</param>
        /// <returns>一个包含所有文件分析结果的 <see cref="ACFilterSheetSpec"/> 列表。</returns>
        public async Task<List<ACFilterSheetSpec>> ParseAllComtrade(Action<int> Notify, Func<ACFilterSheetSpec, Task>? onResultReady = null, bool clearSignalPictureAfterCallback = true, bool collectResults = true) {
            try {
                var processedCount = 0;
                if (ACFilterData.Count == 0) {
                    await GetFilterData();
                }
                var results = new ConcurrentBag<ACFilterSheetSpec>();

                // 两级生产者-消费者：Stage1 读取 CFG/DAT（异步通道背压），Stage2 计算/绘图
                var cfgChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(6) {
                    SingleWriter = true,
                    SingleReader = false,
                    FullMode = BoundedChannelFullMode.Wait
                });
                var parsedChannel = Channel.CreateBounded<ComtradeInfo>(new BoundedChannelOptions(6) {
                    SingleWriter = false,
                    SingleReader = false,
                    FullMode = BoundedChannelFullMode.Wait
                });

                var producer = Task.Run(async () => {
                    foreach (var cfg in AllDataPath) {
                        await cfgChannel.Writer.WriteAsync(cfg);
                    }
                    cfgChannel.Writer.Complete();
                });

                var ioWorkers = Enumerable.Range(0, IoWorkerCount).Select(_ => Task.Run(async () => {
                    await foreach (var cfgPath in cfgChannel.Reader.ReadAllAsync()) {
                        try {
                            var info = await LoadComtradeAsync(cfgPath);
                            if (info is not null) {
                                await parsedChannel.Writer.WriteAsync(info);
                            }
                        } catch {
                        }
                    }
                })).ToArray();

                var processWorkers = Enumerable.Range(0, ProcessWorkerCount).Select(_ => Task.Run(async () => {
                    var plotter = new ACFilterPlotter(ACFilterData);
                    await foreach (var info in parsedChannel.Reader.ReadAllAsync()) {
                        try {
                            var perData = ProcessComtrade(info, plotter);
                            var current = Interlocked.Increment(ref processedCount);
                            Notify(current);
                            if (perData is not null) {
                                if (onResultReady is not null) {
                                    await onResultReady(perData);
                                    if (clearSignalPictureAfterCallback) {
                                        perData.SignalPicture = Array.Empty<byte>();
                                    }
                                }
                                if (collectResults) {
                                    results.Add(perData);
                                }
                            }
                        } catch {
                        }
                    }
                })).ToArray();

                await producer;
                await Task.WhenAll(ioWorkers);
                parsedChannel.Writer.Complete();
                await Task.WhenAll(processWorkers);

                return collectResults ? results.ToList() : new List<ACFilterSheetSpec>();
            } catch {
                return new List<ACFilterSheetSpec>();
            }
        }

        /// <summary>
        /// 【流式增强】支持对“每个 cfg 文件”的处理结果/跳过进行回调（用于写入 SQLite 的 processed_files 表）。
        /// </summary>
        public async Task<List<ACFilterSheetSpec>> ParseAllComtrade(
            Action<int> Notify,
            Func<ComtradeInfo, ACFilterSheetSpec?, Task>? onComtradeProcessed,
            Func<string, Storage.ProcessedComtradeFileStatus, Task>? onCfgFinalized,
            Func<ACFilterSheetSpec, Task>? onResultReady = null,
            bool clearSignalPictureAfterCallback = true,
            bool collectResults = true) {
            try {
                var processedCount = 0;
                if (ACFilterData.Count == 0) {
                    await GetFilterData();
                }
                var results = new ConcurrentBag<ACFilterSheetSpec>();

                var cfgChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(6) {
                    SingleWriter = true,
                    SingleReader = false,
                    FullMode = BoundedChannelFullMode.Wait
                });
                var parsedChannel = Channel.CreateBounded<ComtradeInfo>(new BoundedChannelOptions(6) {
                    SingleWriter = false,
                    SingleReader = false,
                    FullMode = BoundedChannelFullMode.Wait
                });

                var producer = Task.Run(async () => {
                    foreach (var cfg in AllDataPath) {
                        await cfgChannel.Writer.WriteAsync(cfg);
                    }
                    cfgChannel.Writer.Complete();
                });

                var ioWorkers = Enumerable.Range(0, IoWorkerCount).Select(_ => Task.Run(async () => {
                    await foreach (var cfgPath in cfgChannel.Reader.ReadAllAsync()) {
                        try {
                            var info = await LoadComtradeAsync(cfgPath);
                            if (info is not null) {
                                await parsedChannel.Writer.WriteAsync(info);
                            } else {
                                if (onCfgFinalized is not null) {
                                    await onCfgFinalized(cfgPath, Storage.ProcessedComtradeFileStatus.SkippedNoMatch);
                                }
                            }
                        } catch {
                            // 读取失败也计入“读过了”
                            if (onCfgFinalized is not null) {
                                await onCfgFinalized(cfgPath, Storage.ProcessedComtradeFileStatus.Failed);
                            }
                        }
                    }
                })).ToArray();

                var processWorkers = Enumerable.Range(0, ProcessWorkerCount).Select(_ => Task.Run(async () => {
                    var plotter = new ACFilterPlotter(ACFilterData);
                    await foreach (var info in parsedChannel.Reader.ReadAllAsync()) {
                        ACFilterSheetSpec? perData = null;
                        try {
                            perData = ProcessComtrade(info, plotter);
                            var current = Interlocked.Increment(ref processedCount);
                            Notify(current);

                            if (perData is not null) {
                                if (onResultReady is not null) {
                                    await onResultReady(perData);
                                    if (clearSignalPictureAfterCallback) {
                                        perData.SignalPicture = Array.Empty<byte>();
                                    }
                                }
                                if (collectResults) {
                                    results.Add(perData);
                                }
                            }
                        } catch {
                            // ignore
                        } finally {
                            if (onComtradeProcessed is not null) {
                                try {
                                    await onComtradeProcessed(info, perData);
                                } catch {
                                }
                            }
                        }
                    }
                })).ToArray();

                await producer;
                await Task.WhenAll(ioWorkers);
                parsedChannel.Writer.Complete();
                await Task.WhenAll(processWorkers);

                return collectResults ? results.ToList() : new List<ACFilterSheetSpec>();
            } catch {
                return new List<ACFilterSheetSpec>();
            }
        }
        private async Task<ComtradeInfo?> LoadComtradeAsync(string cfgPath) {
            // 先只读 CFG（不加载 DAT），根据通道名预过滤，避免无关文件加载大数组
            var comtradeInfo = await Comtrade.ReadComtradeAsync(cfgPath, loadDat: false);

            if (_filtersByPhaseASwitchClose.Count == 0) {
                // 防御：如果配置没加载成功，退回到加载 DAT 保持旧行为
                await comtradeInfo.EnsureDatLoadedAsync();
                return comtradeInfo;
            }

            var digitalNames = new HashSet<string>(comtradeInfo.DData.Select(d => d.Name), StringComparer.Ordinal);
            var analogNames = new HashSet<string>(comtradeInfo.AData.Select(a => a.Name), StringComparer.Ordinal);
            var normalizedDigitalNames = new HashSet<string>(digitalNames.Select(ChannelNameMatcher.Normalize), StringComparer.Ordinal);
            var normalizedAnalogNames = new HashSet<string>(analogNames.Select(ChannelNameMatcher.Normalize), StringComparer.Ordinal);

            // 只要存在任意一个滤波器配置在当前 CFG 中能完整匹配所需通道，就认为“相关”
            foreach (var digitalName in digitalNames) {
                if (_filtersByPhaseASwitchClose.TryGetValue(ChannelNameMatcher.Normalize(digitalName), out var f) &&
                    HasRequiredChannels(f, normalizedDigitalNames, normalizedAnalogNames)) {
                    await comtradeInfo.EnsureDatLoadedAsync();
                    return comtradeInfo;
                }
            }

            return null;
        }

        private static bool HasRequiredChannels(ACFilter f, HashSet<string> normalizedDigitalNames, HashSet<string> normalizedAnalogNames) {
            return
                // digital
                normalizedDigitalNames.Contains(ChannelNameMatcher.Normalize(f.PhaseASwitchClose)) &&
                normalizedDigitalNames.Contains(ChannelNameMatcher.Normalize(f.PhaseBSwitchClose)) &&
                normalizedDigitalNames.Contains(ChannelNameMatcher.Normalize(f.PhaseCSwitchClose)) &&
                normalizedDigitalNames.Contains(ChannelNameMatcher.Normalize(f.PhaseASwitchOpen)) &&
                normalizedDigitalNames.Contains(ChannelNameMatcher.Normalize(f.PhaseBSwitchOpen)) &&
                normalizedDigitalNames.Contains(ChannelNameMatcher.Normalize(f.PhaseCSwitchOpen)) &&
                // analog
                normalizedAnalogNames.Contains(ChannelNameMatcher.Normalize(f.PhaseACurrentWave)) &&
                normalizedAnalogNames.Contains(ChannelNameMatcher.Normalize(f.PhaseBCurrentWave)) &&
                normalizedAnalogNames.Contains(ChannelNameMatcher.Normalize(f.PhaseCCurrentWave)) &&
                normalizedAnalogNames.Contains(ChannelNameMatcher.Normalize(f.PhaseAVoltageWave)) &&
                normalizedAnalogNames.Contains(ChannelNameMatcher.Normalize(f.PhaseBVoltageWave)) &&
                normalizedAnalogNames.Contains(ChannelNameMatcher.Normalize(f.PhaseCVoltageWave));
        }

        private ACFilterSheetSpec? ProcessComtrade(ComtradeInfo comtradeInfo, ACFilterPlotter plotter) {
            try {
                var retData = new ACFilterSheetSpec();
                var matchedObjects = from a in comtradeInfo.DData
                                     join b in ACFilterData
                                     on ChannelNameMatcher.Normalize(a.Name) equals ChannelNameMatcher.Normalize(b.PhaseASwitchClose)
                                     select (a, b);
                retData.Time = comtradeInfo.dt1;
                var TimeUnit = comtradeInfo.Samp / 1000;
                foreach (var obj in matchedObjects) {
                    if (obj.a.IsTR) {
                        if (obj.a.Data[0] == 0) {
                            retData.SwitchType = SwitchType.Close;
                        } else {
                            retData.SwitchType = SwitchType.Open;
                        }
                        if (retData.SwitchType == SwitchType.Close) {
                            if (UseSlidingWindowAlgorithm) {
                                Parallel.Invoke(
                                    () => retData.PhaseATimeInterval = comtradeInfo.SwitchCloseTimeIntervalWithSlidingWindow(obj.b.PhaseASwitchOpen, obj.b.PhaseACurrentWave) / TimeUnit,
                                    () => retData.PhaseBTimeInterval = comtradeInfo.SwitchCloseTimeIntervalWithSlidingWindow(obj.b.PhaseBSwitchOpen, obj.b.PhaseBCurrentWave) / TimeUnit,
                                    () => retData.PhaseCTimeInterval = comtradeInfo.SwitchCloseTimeIntervalWithSlidingWindow(obj.b.PhaseCSwitchOpen, obj.b.PhaseCCurrentWave) / TimeUnit
                                    );
                            } else {
                                Parallel.Invoke(
                                    () => retData.PhaseATimeInterval = comtradeInfo.SwitchCloseTimeInterval(obj.b.PhaseASwitchOpen, obj.b.PhaseACurrentWave) / TimeUnit,
                                    () => retData.PhaseBTimeInterval = comtradeInfo.SwitchCloseTimeInterval(obj.b.PhaseBSwitchOpen, obj.b.PhaseBCurrentWave) / TimeUnit,
                                    () => retData.PhaseCTimeInterval = comtradeInfo.SwitchCloseTimeInterval(obj.b.PhaseCSwitchOpen, obj.b.PhaseCCurrentWave) / TimeUnit
                                    );
                            }

                            var closingResistorDuration = comtradeInfo.DetectClosingResistorDurations(obj.b);
                            retData.PhaseAClosingResistorDurationMs = closingResistorDuration?.PhaseADurationMs ?? 0;
                            retData.PhaseBClosingResistorDurationMs = closingResistorDuration?.PhaseBDurationMs ?? 0;
                            retData.PhaseCClosingResistorDurationMs = closingResistorDuration?.PhaseCDurationMs ?? 0;

                            var voltageZeroCrossingAction = new Action(() => {
                                var currentStartA = UseSlidingWindowAlgorithm ? comtradeInfo.DetectCurrentStartIndexWithSlidingWindow(obj.b.PhaseACurrentWave) : comtradeInfo.AData.GetACFilterAnalog(obj.b.PhaseACurrentWave)?.DetectCurrentStartIndex() ?? 0;
                                if (currentStartA > 0) {
                                    var voltageZeroCrossingsA = comtradeInfo.AData.GetACFilterAnalog(obj.b.PhaseAVoltageWave)?.DetectVoltageZeroCrossings();
                                    if (voltageZeroCrossingsA != null && voltageZeroCrossingsA.Any()) {
                                        var nearestZCA = voltageZeroCrossingsA.OrderBy(z => Math.Abs(z - currentStartA)).First();
                                        retData.PhaseAVoltageZeroCrossingDiff = (currentStartA - nearestZCA) / TimeUnit;
                                    }
                                }

                                var currentStartB = UseSlidingWindowAlgorithm ? comtradeInfo.DetectCurrentStartIndexWithSlidingWindow(obj.b.PhaseBCurrentWave) : comtradeInfo.AData.GetACFilterAnalog(obj.b.PhaseBCurrentWave)?.DetectCurrentStartIndex() ?? 0;
                                if (currentStartB > 0) {
                                    var voltageZeroCrossingsB = comtradeInfo.AData.GetACFilterAnalog(obj.b.PhaseBVoltageWave)?.DetectVoltageZeroCrossings();
                                    if (voltageZeroCrossingsB != null && voltageZeroCrossingsB.Any()) {
                                        var nearestZCB = voltageZeroCrossingsB.OrderBy(z => Math.Abs(z - currentStartB)).First();
                                        retData.PhaseBVoltageZeroCrossingDiff = (currentStartB - nearestZCB) / TimeUnit;
                                    }
                                }

                                var currentStartC = UseSlidingWindowAlgorithm ? comtradeInfo.DetectCurrentStartIndexWithSlidingWindow(obj.b.PhaseCCurrentWave) : comtradeInfo.AData.GetACFilterAnalog(obj.b.PhaseCCurrentWave)?.DetectCurrentStartIndex() ?? 0;
                                if (currentStartC > 0) {
                                    var voltageZeroCrossingsC = comtradeInfo.AData.GetACFilterAnalog(obj.b.PhaseCVoltageWave)?.DetectVoltageZeroCrossings();
                                    if (voltageZeroCrossingsC != null && voltageZeroCrossingsC.Any()) {
                                        var nearestZCC = voltageZeroCrossingsC.OrderBy(z => Math.Abs(z - currentStartC)).First();
                                        retData.PhaseCVoltageZeroCrossingDiff = (currentStartC - nearestZCC) / TimeUnit;
                                    }
                                }
                            });
                            voltageZeroCrossingAction.Invoke();
                        } else {
                            if (UseSlidingWindowAlgorithm) {
                                Parallel.Invoke(
                                    () => retData.PhaseATimeInterval = comtradeInfo.SwitchOpenTimeIntervalWithSlidingWindow(obj.b.PhaseASwitchClose, obj.b.PhaseACurrentWave) / TimeUnit,
                                    () => retData.PhaseBTimeInterval = comtradeInfo.SwitchOpenTimeIntervalWithSlidingWindow(obj.b.PhaseBSwitchClose, obj.b.PhaseBCurrentWave) / TimeUnit,
                                    () => retData.PhaseCTimeInterval = comtradeInfo.SwitchOpenTimeIntervalWithSlidingWindow(obj.b.PhaseCSwitchClose, obj.b.PhaseCCurrentWave) / TimeUnit
                                    );
                            } else {
                                Parallel.Invoke(
                                    () => retData.PhaseATimeInterval = comtradeInfo.SwitchOpenTimeInterval(obj.b.PhaseASwitchClose, obj.b.PhaseACurrentWave) / TimeUnit,
                                    () => retData.PhaseBTimeInterval = comtradeInfo.SwitchOpenTimeInterval(obj.b.PhaseBSwitchClose, obj.b.PhaseBCurrentWave) / TimeUnit,
                                    () => retData.PhaseCTimeInterval = comtradeInfo.SwitchOpenTimeInterval(obj.b.PhaseCSwitchClose, obj.b.PhaseCCurrentWave) / TimeUnit
                                    );
                            }
                        }
                        var PhaseASwitchClose = 0;
                        var PhaseBSwitchClose = 0;
                        var PhaseCSwitchClose = 0;
                        var PhaseASwitchOpen = 0;
                        var PhaseBSwitchOpen = 0;
                        var PhaseCSwitchOpen = 0;
                        Parallel.Invoke(
                            () => PhaseASwitchClose = comtradeInfo.DData.GetACFilterDigital(obj.b.PhaseASwitchClose).GetChangePointCount(),
                            () => PhaseBSwitchClose = comtradeInfo.DData.GetACFilterDigital(obj.b.PhaseBSwitchClose).GetChangePointCount(),
                            () => PhaseCSwitchClose = comtradeInfo.DData.GetACFilterDigital(obj.b.PhaseCSwitchClose).GetChangePointCount(),
                            () => PhaseASwitchOpen = comtradeInfo.DData.GetACFilterDigital(obj.b.PhaseASwitchOpen).GetChangePointCount(),
                            () => PhaseBSwitchOpen = comtradeInfo.DData.GetACFilterDigital(obj.b.PhaseBSwitchOpen).GetChangePointCount(),
                            () => PhaseCSwitchOpen = comtradeInfo.DData.GetACFilterDigital(obj.b.PhaseCSwitchOpen).GetChangePointCount()
                            );

                        if (retData.SwitchType == SwitchType.Open) {
                            var arcReignitionA = comtradeInfo.DetectArcReignition(obj.b.PhaseACurrentWave);
                            var arcReignitionB = comtradeInfo.DetectArcReignition(obj.b.PhaseBCurrentWave);
                            var arcReignitionC = comtradeInfo.DetectArcReignition(obj.b.PhaseCCurrentWave);
                            retData.PhaseAHasArcReignition = arcReignitionA.HasReignition;
                            retData.PhaseBHasArcReignition = arcReignitionB.HasReignition;
                            retData.PhaseCHasArcReignition = arcReignitionC.HasReignition;
                        }

                        if (PhaseASwitchClose > 1 || PhaseBSwitchClose > 1 || PhaseCSwitchClose > 1 ||
                            PhaseASwitchOpen > 1 || PhaseBSwitchOpen > 1 || PhaseCSwitchOpen > 1 ||
                            retData.PhaseATimeInterval <= 0 ||
                            retData.PhaseBTimeInterval <= 0 ||
                            retData.PhaseCTimeInterval <= 0 ||
                            retData.PhaseAHasArcReignition ||
                            retData.PhaseBHasArcReignition ||
                            retData.PhaseCHasArcReignition) {
                            retData.WorkType = WorkType.Error;
                        } else {
                            retData.WorkType = WorkType.Ok;
                        }
                        retData.Name = obj.b.Name;
                        var plotData = comtradeInfo.ClipComtradeWithFilters(obj.b, retData);
                        var voltagePlot = plotter.PlotDataVoltage(plotData.VoltageData);
                        var currentPlot = plotter.PlotDataCurrent(plotData.DigitalData, plotData.CurrentData);
                        retData.SignalPicture = ImageUtils.CombineImages(voltagePlot, currentPlot);
                        return retData;
                    }
                }
            } catch {
                return null;
            }
            return null;
        }

        /// <summary>
        /// 异步解析单个COMTRADE文件。
        /// </summary>
        /// <param name="cfgPath">COMTRADE配置文件的路径 (.cfg)。</param>
        /// <param name="plotter">用于生成波形图的 <see cref="ACFilterPlotter"/> 实例。</param>
        /// <returns>分析结果 <see cref="ACFilterSheetSpec"/>，如果文件无效或不包含相关数据，则返回 null。</returns>
        public async Task<ACFilterSheetSpec?> ParsePerComtrade(string cfgPath, ACFilterPlotter plotter) {
            if (ACFilterData.Count == 0) {
                await GetFilterData();
            }

            var info = await LoadComtradeAsync(cfgPath);
            if (info is null) return null;
            return ProcessComtrade(info, plotter);
        }

        /// <summary>
        /// 解析单个COMTRADE文件，并返回其最终处理状态，供实时监视/增量处理入口使用。
        /// </summary>
        public async Task<(ComtradeInfo? Info, ACFilterSheetSpec? Spec, Storage.ProcessedComtradeFileStatus Status)> ParsePerComtradeWithStatus(
            string cfgPath,
            ACFilterPlotter plotter) {
            try {
                if (ACFilterData.Count == 0) {
                    await GetFilterData();
                }

                var info = await LoadComtradeAsync(cfgPath);
                if (info is null) {
                    return (null, null, Storage.ProcessedComtradeFileStatus.SkippedNoMatch);
                }

                var spec = ProcessComtrade(info, plotter);
                return (info, spec, spec is null
                    ? Storage.ProcessedComtradeFileStatus.ProcessedNoResult
                    : Storage.ProcessedComtradeFileStatus.Processed);
            } catch {
                return (null, null, Storage.ProcessedComtradeFileStatus.Failed);
            }
        }

    }
}
