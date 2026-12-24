using System.CommandLine;
using System.CommandLine.Invocation;
using Spectre.Console;
using ModerBox.Comtrade.FilterWaveform;
using ModerBox.Cli.Infrastructure;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModerBox.Cli.Commands;

public static class FilterWaveformCommand
{
    public static Command Create()
    {
        var sourceOption = new Option<string>(
            name: "--source",
            description: "波形文件目录")
        {
            IsRequired = true
        };
        sourceOption.AddAlias("-s");

        var targetOption = new Option<string>(
            name: "--target",
            description: "输出 Excel 文件路径",
            getDefaultValue: () => "");
        targetOption.AddAlias("-t");

        var oldAlgorithmOption = new Option<bool>(
            name: "--old-algorithm",
            description: "使用旧算法");

        var ioWorkersOption = new Option<int>(
            name: "--io-workers",
            description: "IO 工作线程数",
            getDefaultValue: () => 4);

        var processWorkersOption = new Option<int>(
            name: "--process-workers",
            description: "处理工作线程数",
            getDefaultValue: () => 6);

        var command = new Command("filter", "滤波器分合闸波形检测");
        command.AddAlias("f");
        command.AddOption(sourceOption);
        command.AddOption(targetOption);
        command.AddOption(oldAlgorithmOption);
        command.AddOption(ioWorkersOption);
        command.AddOption(processWorkersOption);

        command.SetHandler(async (InvocationContext context) =>
        {
            var source = context.ParseResult.GetValueForOption(sourceOption)!;
            var target = context.ParseResult.GetValueForOption(targetOption) ?? "";
            var oldAlgorithm = context.ParseResult.GetValueForOption(oldAlgorithmOption);
            var useNewAlgorithm = !oldAlgorithm;
            var ioWorkers = context.ParseResult.GetValueForOption(ioWorkersOption);
            var processWorkers = context.ParseResult.GetValueForOption(processWorkersOption);
            var isJson = GlobalJsonOption.IsJsonMode;

            if (string.IsNullOrEmpty(target))
            {
                target = Path.Combine(source, "滤波器分合闸波形检测.xlsx");
            }

            if (!Directory.Exists(source))
            {
                if (isJson)
                    WriteJson(new FilterWaveformJsonResult { Success = false, Error = $"目录不存在: {source}" });
                else
                    AnsiConsole.MarkupLine($"[red]错误: 目录不存在: {source}[/]");
                context.ExitCode = ExitCodes.Error;
                return;
            }

            if (!isJson)
            {
                AnsiConsole.MarkupLine($"[cyan]开始滤波器分合闸波形检测...[/]");
                AnsiConsole.MarkupLine($"  源目录: {source}");
                AnsiConsole.MarkupLine($"  输出文件: {target}");
                AnsiConsole.MarkupLine($"  使用新算法: {(useNewAlgorithm ? "是" : "否")}");
                AnsiConsole.MarkupLine($"  IO工作线程: {ioWorkers}");
                AnsiConsole.MarkupLine($"  处理工作线程: {processWorkers}");
            }
            else
            {
                StatusWriter.WriteLine($"开始滤波器分合闸波形检测... 源目录: {source}");
            }

            var totalFiles = 0;
            var processedFiles = 0;

            try
            {
                await FilterWaveformStreamingFacade.ExecuteToExcelWithSqliteAsync(
                    source,
                    target,
                    useNewAlgorithm,
                    ioWorkers,
                    processWorkers,
                    (processed, total) =>
                    {
                        totalFiles = total;
                        processedFiles = processed;
                        if (isJson)
                            StatusWriter.WriteLine($"处理进度: {processed}/{total}");
                        else
                        {
                            var percent = total > 0 ? (int)(processed * 100.0 / total) : 0;
                            AnsiConsole.MarkupLine($"[cyan]处理进度: {processed}/{total} ({percent}%)[/]");
                        }
                    });

                if (isJson)
                    WriteJson(new FilterWaveformJsonResult { Success = true, TotalFiles = totalFiles, ProcessedFiles = processedFiles });
                else
                {
                    AnsiConsole.MarkupLine($"[green]✓ 滤波器分合闸波形检测完成![/]");
                    AnsiConsole.MarkupLine($"  输出文件: {target}");
                }
                context.ExitCode = ExitCodes.Success;
            }
            catch (Exception ex)
            {
                if (isJson)
                    WriteJson(new FilterWaveformJsonResult { Success = false, Error = ex.Message });
                else
                    AnsiConsole.MarkupLine($"[red]错误: {ex.Message}[/]");
                context.ExitCode = ExitCodes.Error;
            }
        });

        return command;
    }

    private static void WriteJson(FilterWaveformJsonResult result) {
        var json = JsonSerializer.Serialize(result, FilterWaveformJsonContext.Default.FilterWaveformJsonResult);
        Console.Out.Write(json);
    }
}

internal sealed class FilterWaveformJsonResult {
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("totalFiles")]
    public int? TotalFiles { get; set; }

    [JsonPropertyName("processedFiles")]
    public int? ProcessedFiles { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(FilterWaveformJsonResult))]
internal partial class FilterWaveformJsonContext : JsonSerializerContext {
}
