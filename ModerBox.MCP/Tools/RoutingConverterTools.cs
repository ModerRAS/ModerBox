using System.ComponentModel;
using ModelContextProtocol.Server;
using ModerBox.RoutingConverter;

namespace ModerBox.MCP.Tools;

/// <summary>MCP 返回的一条转换日志。</summary>
public sealed class RoutingConverterLogMessage
{
    public string Time { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>MCP 工具 GenerateRouteXml 的结构化结果（错误也通过 Success=false + ErrorMessage 返回，不抛给 SDK）。</summary>
public sealed class GenerateRouteXmlToolResult
{
    public bool Success { get; set; }
    public string? RouteXmlPath { get; set; }
    public string? BackupZipPath { get; set; }
    public string? SourceXlsEntryName { get; set; }
    public string? ErrorMessage { get; set; }
    public List<RoutingConverterLogMessage> Messages { get; set; } = new();
    public string LogText { get; set; } = string.Empty;
}

/// <summary>MCP 工具 GenerateDatFiles 的结构化结果（错误也通过 Success=false + ErrorMessage 返回，不抛给 SDK）。</summary>
public sealed class GenerateDatFilesToolResult
{
    public bool Success { get; set; }
    public string? OutputZipPath { get; set; }
    public string? WorkbookPath { get; set; }
    public string? RouteXmlPath { get; set; }
    public string? OriginalZipPath { get; set; }
    public string? ErrorMessage { get; set; }
    public List<GeneratedDatFile> GeneratedDatFiles { get; set; } = new();
    public List<RoutingConverterLogMessage> Messages { get; set; } = new();
    public string LogText { get; set; } = string.Empty;
}

/// <summary>巡检路线转换的 MCP 工具：阶段一生成 route.xml；阶段二生成 .dat、回填工作簿并打包结果 ZIP。</summary>
[McpServerToolType]
public static class RoutingConverterTools
{
    [McpServerTool, Description("巡检路线转换阶段一：从巡检计划 ZIP 生成 route.xml（并在同目录创建 DCIM 目录与 “原名 - Original.zip” 备份）。返回结构化结果、日志与可读错误，不抛业务异常。")]
    public static GenerateRouteXmlToolResult GenerateRouteXml(
        [Description("巡检计划 ZIP 的完整路径；ZIP 内应包含一个 .xls 工作簿（可在任意层级）。")] string zipPath)
    {
        try
        {
            RouteGenerationResult result = new RoutingConverterService().GenerateRouteXml(zipPath);
            var messages = MapMessages(result.Messages);
            return new GenerateRouteXmlToolResult
            {
                Success = result.Success,
                RouteXmlPath = result.RouteXmlPath,
                BackupZipPath = result.BackupZipPath,
                SourceXlsEntryName = result.SourceXlsEntryName,
                ErrorMessage = result.ErrorMessage,
                Messages = messages,
                LogText = BuildLogText(messages)
            };
        }
        catch (Exception ex)
        {
            string error = $"生成 route.xml 异常：{ex.Message}";
            var messages = new List<RoutingConverterLogMessage>
            {
                new RoutingConverterLogMessage { Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Level = "Error", Message = error }
            };
            return new GenerateRouteXmlToolResult { Success = false, ErrorMessage = error, Messages = messages, LogText = error };
        }
    }

    [McpServerTool, Description("巡检路线转换阶段二：根据巡检目录中的 route.xml 与原始计划 ZIP 生成热像 .dat、回填 XLS、打包结果 ZIP（含 DCIM 附件）。真实 .dat 需要已授权 FLIR SDK 与随构建部署的 flir-bridge；读取失败逐图警告并继续。返回结构化结果、日志与可读错误。")]
    public static GenerateDatFilesToolResult GenerateDatFiles(
        [Description("巡检目录路径；顶层需包含 route.xml，以及完整路径含 original 且扩展名为 .zip 的原始计划 ZIP（目录路径本身含 original 也可匹配）。")] string directoryPath)
    {
        try
        {
            DatGenerationResult result = new RoutingConverterService().GenerateDatFiles(directoryPath);
            var messages = MapMessages(result.Messages);
            return new GenerateDatFilesToolResult
            {
                Success = result.Success,
                OutputZipPath = result.OutputZipPath,
                WorkbookPath = result.WorkbookPath,
                RouteXmlPath = result.RouteXmlPath,
                OriginalZipPath = result.OriginalZipPath,
                ErrorMessage = result.ErrorMessage,
                GeneratedDatFiles = result.GeneratedDatFiles.ToList(),
                Messages = messages,
                LogText = BuildLogText(messages)
            };
        }
        catch (Exception ex)
        {
            string error = $"生成 .DAT 文件异常：{ex.Message}";
            var messages = new List<RoutingConverterLogMessage>
            {
                new RoutingConverterLogMessage { Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Level = "Error", Message = error }
            };
            return new GenerateDatFilesToolResult { Success = false, ErrorMessage = error, Messages = messages, LogText = error };
        }
    }

    private static List<RoutingConverterLogMessage> MapMessages(IReadOnlyList<ConversionLogEntry> entries)
    {
        var messages = new List<RoutingConverterLogMessage>(entries.Count);
        foreach (ConversionLogEntry entry in entries)
        {
            messages.Add(new RoutingConverterLogMessage
            {
                Time = entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                Level = entry.Level.ToString(),
                Message = entry.Message
            });
        }
        return messages;
    }

    private static string BuildLogText(List<RoutingConverterLogMessage> messages)
        => string.Join(Environment.NewLine, messages.Select(m => $"[{m.Time}] {m.Level}: {m.Message}"));
}
