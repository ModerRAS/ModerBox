using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModerBox.Comtrade.WaveformViewer;

public sealed class WaveformConfigLoadResult {
    public int LoadedDocuments { get; init; }
    public int RestoredTraces { get; init; }
    public List<string> Warnings { get; init; } = new();
    public int SkippedItems => Warnings.Count;
}

public sealed class WaveformConfigDto {
    public int Version { get; set; } = 1;
    public int ActivePageIndex { get; set; }
    public int ViewStart { get; set; }
    public int ViewEnd { get; set; }
    public int Cursor0 { get; set; }
    public int Cursor1 { get; set; }
    public int ValueDisplay { get; set; }
    public int ValueDecimals { get; set; } = 2;
    public string TimeUnit { get; set; } = "ms";
    public double TimeZoom { get; set; } = 1;
    public bool TimeRelativeToCursor0 { get; set; }
    public bool ColorMode { get; set; } = true;
    public string Background { get; set; } = "#000000";
    public List<string> Documents { get; set; } = new();
    public List<WaveformPageDto> Pages { get; set; } = new();
}

public sealed class WaveformPageDto {
    public string Name { get; set; } = "";
    public int YZoom { get; set; } = 1;
    public List<WaveformGroupDto> Groups { get; set; } = new();
}

public sealed class WaveformGroupDto {
    public bool IsAnalog { get; set; }
    public List<WaveformTraceDto> Traces { get; set; } = new();
}

public sealed class WaveformTraceDto {
    public string DocumentPath { get; set; } = "";
    public int Index { get; set; }
    public string Color { get; set; } = "#FFFFFF";
    public double Scale { get; set; } = 100;
    public double Zoom { get; set; } = 1;
    public bool Visible { get; set; } = true;
}

/// <summary>页签、通道分组、缩放和外观配置的 JSON 持久化；不保存波形采样数据。</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(WaveformConfigDto))]
internal partial class WaveformConfigJsonContext : JsonSerializerContext {
}

/// <summary>页签、通道分组、缩放和外观配置的 JSON 持久化；不保存波形采样数据。</summary>
public static class WaveformConfigStore {
    private static readonly JsonSerializerOptions JsonOptions = new(WaveformConfigJsonContext.Default.Options) {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
    private static readonly WaveformConfigJsonContext JsonContext = new(JsonOptions);

    public static WaveformConfigDto Capture(WaveformWorkspace workspace) {
        ArgumentNullException.ThrowIfNull(workspace);
        return new WaveformConfigDto {
            Version = 1,
            ActivePageIndex = workspace.ActivePageIndex,
            ViewStart = workspace.ViewStart,
            ViewEnd = workspace.ViewEnd,
            Cursor0 = workspace.Cursor0,
            Cursor1 = workspace.Cursor1,
            ValueDisplay = (int)workspace.ValueDisplay,
            ValueDecimals = (int)Math.Round(workspace.ValueDecimals),
            TimeUnit = workspace.TimeUnit,
            TimeZoom = workspace.TimeZoom,
            TimeRelativeToCursor0 = workspace.TimeRelativeToCursor0,
            ColorMode = workspace.ColorMode,
            Background = $"#{ToByte(workspace.BackgroundR):X2}{ToByte(workspace.BackgroundG):X2}{ToByte(workspace.BackgroundB):X2}",
            Documents = workspace.Documents.Select(d => d.FilePath).Distinct().ToList(),
            Pages = workspace.Pages.Select(p => new WaveformPageDto {
                Name = p.Name,
                YZoom = p.YZoom,
                Groups = p.Groups.Select(g => new WaveformGroupDto {
                    IsAnalog = g.IsAnalog,
                    Traces = g.Traces.Select(t => new WaveformTraceDto {
                        DocumentPath = t.Channel.DocumentPath,
                        Index = t.Channel.Index,
                        Color = t.Color.Hex,
                        Scale = t.Scale,
                        Zoom = t.Zoom,
                        Visible = t.Visible,
                    }).ToList(),
                }).ToList(),
            }).ToList(),
        };
    }

    public static async Task SaveAsync(WaveformWorkspace workspace, string path) {
        ArgumentNullException.ThrowIfNull(workspace);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("配置文件路径为空。", nameof(path));
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        WaveformConfigDto dto = Capture(workspace);
        await using FileStream stream = new(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, dto, JsonContext.WaveformConfigDto).ConfigureAwait(false);
    }

    public static async Task<WaveformConfigDto> ReadAsync(string path) {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("配置文件路径为空。", nameof(path));
        await using FileStream stream = new(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        WaveformConfigDto? dto = await JsonSerializer.DeserializeAsync(stream, JsonContext.WaveformConfigDto).ConfigureAwait(false);
        if (dto == null) throw new InvalidDataException("波形查看器配置文件为空或格式不正确。");
        if (dto.Version != 1) throw new InvalidDataException($"不支持的波形查看器配置版本: {dto.Version}。");
        return dto;
    }

    public static async Task<WaveformConfigLoadResult> LoadIntoAsync(WaveformWorkspace workspace, string path) {
        ArgumentNullException.ThrowIfNull(workspace);
        WaveformConfigDto dto = await ReadAsync(path).ConfigureAwait(false);
        var warnings = new List<string>();
        int loadedDocuments = 0;
        foreach (string documentPath in dto.Documents) {
            if (workspace.Documents.Any(d => string.Equals(d.FilePath, documentPath, StringComparison.OrdinalIgnoreCase))) continue;
            if (!File.Exists(documentPath)) { warnings.Add($"找不到录波文件: {documentPath}"); continue; }
            try {
                WaveformDocument doc = await WaveformDocument.LoadAsync(documentPath).ConfigureAwait(false);
                if (workspace.AddDocument(doc, populateBasePage: false, notify: false)) loadedDocuments++;
            } catch (Exception ex) {
                warnings.Add($"无法加载 {Path.GetFileName(documentPath)}: {ex.Message}");
            }
        }
        var channelMap = new Dictionary<(string Path, bool Analog, int Index), WaveformChannel>();
        foreach (var doc in workspace.Documents) {
            foreach (var channel in doc.Channels) channelMap[(PathKey(channel.DocumentPath), channel.IsAnalog, channel.Index)] = channel;
        }

        var pages = new List<WaveformPage>();
        int restoredTraces = 0;
        for (int pageIndex = 0; pageIndex < WaveformWorkspace.DefaultPageNames.Count; pageIndex++) {
            WaveformPageDto? source = pageIndex < dto.Pages.Count ? dto.Pages[pageIndex] : null;
            var page = new WaveformPage { Name = WaveformWorkspace.DefaultPageNames[pageIndex], YZoom = Math.Clamp(source?.YZoom ?? 1, 1, 10) };
            if (source != null) {
                foreach (var groupDto in source.Groups) {
                    var group = new WaveformGroup { IsAnalog = groupDto.IsAnalog };
                    foreach (var traceDto in groupDto.Traces) {
                        if (!channelMap.TryGetValue((PathKey(traceDto.DocumentPath), groupDto.IsAnalog, traceDto.Index), out var channel)) {
                            warnings.Add($"页面“{page.Name}”中的通道 {Path.GetFileName(traceDto.DocumentPath)}#{traceDto.Index + 1} 已不存在，已跳过。");
                            continue;
                        }
                        if (!group.IsAnalog && channel.IsAnalog) continue;
                        if (group.IsAnalog && !channel.IsAnalog) continue;
                        group.Traces.Add(new WaveformTrace {
                            Channel = channel,
                            Color = WaveformColor.FromHex(traceDto.Color, channel.DefaultColor),
                            Scale = traceDto.Scale > 0 && double.IsFinite(traceDto.Scale) ? traceDto.Scale : 100,
                            Zoom = traceDto.Zoom > 0 && double.IsFinite(traceDto.Zoom) ? traceDto.Zoom : 1,
                            Visible = traceDto.Visible,
                        });
                        restoredTraces++;
                    }
                    if (group.Traces.Count > 0) page.Groups.Add(group);
                }
            }
            pages.Add(page);
        }

        workspace.ReplacePages(pages, Math.Clamp(dto.ActivePageIndex, 0, pages.Count - 1));
        workspace.SetColorMode(dto.ColorMode);
        workspace.SetValueDisplay((WaveformValueDisplay)Math.Clamp(dto.ValueDisplay, 0, 3));
        workspace.SetTimeUnit(dto.TimeUnit);
        workspace.SetTimeRelativeToCursor0(dto.TimeRelativeToCursor0);
        workspace.SetTimeZoom(dto.TimeZoom);
        workspace.SetValueDecimals(dto.ValueDecimals);
        var bg = WaveformColor.FromHex(dto.Background, new WaveformColor(0, 0, 0));
        workspace.SetBackground(bg.R, bg.G, bg.B);
        if (workspace.HasData) {
            int start = Math.Clamp(dto.ViewStart, 0, workspace.LastSampleIndex);
            int end = Math.Clamp(dto.ViewEnd, 0, workspace.LastSampleIndex);
            if (end > start) workspace.SetViewport(start, end);
            workspace.SetCursor0(Math.Clamp(dto.Cursor0, workspace.ViewStart, workspace.ViewEnd));
            workspace.SetCursor1(Math.Clamp(dto.Cursor1, workspace.ViewStart, workspace.ViewEnd));
        }
        return new WaveformConfigLoadResult { LoadedDocuments = loadedDocuments, RestoredTraces = restoredTraces, Warnings = warnings };
    }

    private static string PathKey(string path) {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return path.Trim(); }
    }

    private static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
}
