using System;
using System.Collections.Generic;

namespace ModerBox.RoutingConverter;

/// <summary>日志级别。</summary>
public enum ConversionLogLevel
{
    /// <summary>信息。</summary>
    Info,
    /// <summary>警告（流程继续，但某一步被跳过或降级）。</summary>
    Warning,
    /// <summary>错误（本次操作失败）。</summary>
    Error
}

/// <summary>一条带时间戳的转换日志。</summary>
public sealed class ConversionLogEntry
{
    public ConversionLogEntry(DateTime timestamp, ConversionLogLevel level, string message)
    {
        Timestamp = timestamp;
        Level = level;
        Message = message ?? string.Empty;
    }

    /// <summary>记录时刻（本地时间）。</summary>
    public DateTime Timestamp { get; }

    /// <summary>级别。</summary>
    public ConversionLogLevel Level { get; }

    /// <summary>消息正文。</summary>
    public string Message { get; }

    public override string ToString()
        => $"[{Timestamp:yyyy-MM-dd HH:mm:ss}] {Level}: {Message}";
}

/// <summary>阶段一（Generate Route.xml）的结果。所有可预期的失败都通过结果对象返回，不抛出异常。</summary>
public sealed class RouteGenerationResult
{
    /// <summary>是否成功。只有 route.xml 完整写入后才为 true。</summary>
    public bool Success { get; internal set; }

    /// <summary>调用方传入的巡检计划 ZIP 路径（解析后的绝对路径；输入无效时尽量保留原文）。</summary>
    public string InputZipPath { get; internal set; } = string.Empty;

    /// <summary>成功时最终 route.xml 的绝对路径；失败时为 null。</summary>
    public string? RouteXmlPath { get; internal set; }

    /// <summary>成功创建备份时的备份 ZIP 绝对路径；备份失败或未到该步骤时为 null。</summary>
    public string? BackupZipPath { get; internal set; }

    /// <summary>ZIP 中作为数据源的内嵌 XLS 条目的叶子文件名（entry.Name，不含 ZIP 内目录；条目可在任意层级）。</summary>
    public string? SourceXlsEntryName { get; internal set; }

    /// <summary>本次操作的日志（含 Info / Warning / Error），按时间顺序。</summary>
    public IReadOnlyList<ConversionLogEntry> Messages { get; internal set; } = Array.Empty<ConversionLogEntry>();

    /// <summary>失败时的中文可读原因；成功时为 null。</summary>
    public string? ErrorMessage { get; internal set; }
}

/// <summary>一个成功生成的 .dat 文件记录。</summary>
public sealed class GeneratedDatFile
{
    /// <summary>所属变电站（route.xml 的 Substation/@name）。</summary>
    public string SubstationName { get; internal set; } = string.Empty;

    /// <summary>设备名（route.xml 的 Device/@name）。</summary>
    public string DeviceName { get; internal set; } = string.Empty;

    /// <summary>route.xml 中记录的图片文件名（normalimage 或 abnormalimage）。</summary>
    public string ImageName { get; internal set; } = string.Empty;

    /// <summary>源热像图实际解析到的绝对路径（可能是 FAT32 乱码回退路径）。</summary>
    public string ImagePath { get; internal set; } = string.Empty;

    /// <summary>生成的 .dat 绝对路径（与源热像图同目录）。</summary>
    public string DatPath { get; internal set; } = string.Empty;

    /// <summary>生成的 .dat 纯文件名（写入 Excel 的 Y 或 AB 列）。</summary>
    public string DatFileName { get; internal set; } = string.Empty;

    /// <summary>true 表示由 abnormalimage 生成，false 表示由 normalimage 生成。</summary>
    public bool IsAbnormalImage { get; internal set; }
}

/// <summary>阶段二（Generate .DAT files）的结果。</summary>
public sealed class DatGenerationResult
{
    /// <summary>是否成功生成结果 ZIP。</summary>
    public bool Success { get; internal set; }

    /// <summary>所选巡检目录的绝对路径。</summary>
    public string InputDirectoryPath { get; internal set; } = string.Empty;

    /// <summary>成功时结果 ZIP 的绝对路径；失败时为 null。</summary>
    public string? OutputZipPath { get; internal set; }

    /// <summary>从原始 ZIP 提取并（必要时）改写的工作簿绝对路径。</summary>
    public string? WorkbookPath { get; internal set; }

    /// <summary>实际选用的 route.xml 绝对路径。</summary>
    public string? RouteXmlPath { get; internal set; }

    /// <summary>实际选用的原始计划 ZIP 绝对路径（完整路径小写含 original，且扩展名为 .zip）。</summary>
    public string? OriginalZipPath { get; internal set; }

    /// <summary>本次成功生成的 .dat 列表，按生成顺序。</summary>
    public IReadOnlyList<GeneratedDatFile> GeneratedDatFiles { get; internal set; } = Array.Empty<GeneratedDatFile>();

    /// <summary>本次操作的日志（含 Info / Warning / Error），按时间顺序。</summary>
    public IReadOnlyList<ConversionLogEntry> Messages { get; internal set; } = Array.Empty<ConversionLogEntry>();

    /// <summary>失败时的中文可读原因；成功时为 null。</summary>
    public string? ErrorMessage { get; internal set; }
}
