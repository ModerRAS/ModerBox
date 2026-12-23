using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using NPOI.SS.UserModel;
using ModerBox.RoutingConverter.Internal;

namespace ModerBox.RoutingConverter;

/// <summary>
/// 巡检路线转换服务：阶段一 GenerateRouteXml（计划 ZIP → route.xml）与阶段二 GenerateDatFiles（route.xml + 原始计划 ZIP → 热像 .dat、回填工作簿、结果 ZIP）。
/// 业务全部本地执行，无网络访问。所有可预期失败（输入缺失、格式错误、IO 失败等）通过返回结果对象的 Success/ErrorMessage/Messages 表达，不向调用方抛异常。
/// 服务本身无可变状态，同一实例可重复调用；注入的 IThermalImageReader 的线程安全由调用方负责。
/// </summary>
public sealed partial class RoutingConverterService
{
    private readonly IThermalImageReader? _thermalImageReader;
    private readonly Func<DateTime>? _clock;

    /// <summary>创建使用默认 FLIR 桥读取器（FlirBridgeThermalImageReader）和系统本地时钟的服务。</summary>
    public RoutingConverterService()
    {
    }

    /// <summary>创建带默认注入的服务。thermalImageReader 为 null 表示使用 FlirBridgeThermalImageReader；clock 为 null 表示 DateTime.Now。</summary>
    public RoutingConverterService(IThermalImageReader? thermalImageReader, Func<DateTime>? clock = null)
    {
        _thermalImageReader = thermalImageReader;
        _clock = clock;
    }

    /// <summary>
    /// 阶段一：生成 route.xml。输入是巡检计划 ZIP 的路径；输出 route.xml、备份 “&lt;原名&gt; - Original.zip”（均位于 ZIP 同目录）以及 DCIM 目录。
    /// 不会抛出业务异常；任何失败都返回 Success=false 的结果。
    /// </summary>
    public RouteGenerationResult GenerateRouteXml(string zipPath)
        => GenerateRouteXmlCore(zipPath);

    /// <summary>
    /// 阶段二：生成 .dat、回填工作簿并打包结果 ZIP。directoryPath 为巡检目录。
    /// thermalImageReader 非 null 时优先于构造函数注入的读取器；两者都为 null 时使用 FlirBridgeThermalImageReader。
    /// 不会抛出业务异常；任何失败都返回 Success=false 的结果。
    /// </summary>
    public DatGenerationResult GenerateDatFiles(string directoryPath, IThermalImageReader? thermalImageReader = null)
        => GenerateDatFilesCore(directoryPath, thermalImageReader ?? _thermalImageReader ?? new FlirBridgeThermalImageReader(), _clock ?? (() => DateTime.Now));

    // ------------------------------------------------------------------ 阶段一

    private RouteGenerationResult GenerateRouteXmlCore(string zipPath)
    {
        var messages = new List<ConversionLogEntry>();
        void Log(ConversionLogLevel level, string message)
            => messages.Add(new ConversionLogEntry(DateTime.Now, level, message));
        string fullZip = zipPath ?? string.Empty;
        string? backupPath = null;
        RouteGenerationResult Fail(string error)
        {
            Log(ConversionLogLevel.Error, error);
            return new RouteGenerationResult
            {
                Success = false,
                InputZipPath = fullZip,
                RouteXmlPath = null,
                BackupZipPath = backupPath,
                SourceXlsEntryName = null,
                Messages = messages.AsReadOnly(),
                ErrorMessage = error
            };
        }

        try
        {
            if (string.IsNullOrWhiteSpace(zipPath)) return Fail("未指定巡检计划 ZIP 文件路径。");
            fullZip = Path.GetFullPath(zipPath);
            if (!File.Exists(fullZip)) return Fail($"巡检计划 ZIP 不存在：{fullZip}");
            string directory = Path.GetDirectoryName(fullZip) ?? throw new InvalidOperationException("无法确定 ZIP 所在目录。");

            byte[] xlsBytes;
            string entryName;
            try
            {
                using var fs = new FileStream(fullZip, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: CodePageEncoding.Gbk);
                ZipArchiveEntry? entry = null;
                foreach (ZipArchiveEntry candidate in archive.Entries)
                {
                    if (!IsTopLevelZipEntryName(candidate.FullName)) continue;
                    if (!candidate.FullName.EndsWith(".xls", StringComparison.OrdinalIgnoreCase)) continue;
                    entry = candidate;
                    break;
                }
                if (entry == null)
                    return Fail($"ZIP 顶层未找到 .xls 工作簿：{fullZip}");
                entryName = entry.FullName;
                using Stream entryStream = entry.Open();
                using var buffer = new MemoryStream();
                entryStream.CopyTo(buffer);
                xlsBytes = buffer.ToArray();
            }
            catch (InvalidDataException ex)
            {
                return Fail($"ZIP 读取失败（文件损坏或不是有效 ZIP）：{fullZip}：{ex.Message}");
            }
            catch (IOException ex)
            {
                return Fail($"ZIP 读取失败（IO 错误）：{fullZip}：{ex.Message}");
            }

            Log(ConversionLogLevel.Info, $"使用 ZIP 内工作簿：{entryName}");
            List<PlanSheetData> sheets;
            try
            {
                using var workbookStream = new MemoryStream(xlsBytes, writable: false);
                IWorkbook workbook = WorkbookFactory.Create(workbookStream, false);
                try
                {
                    sheets = RoutingPlanWorkbook.ReadSubstationSheets(workbook);
                }
                finally
                {
                    try { (workbook as IDisposable)?.Dispose(); } catch { }
                }
            }
            catch (RoutingPlanFormatException ex)
            {
                return Fail(ex.Message);
            }
            catch (Exception ex)
            {
                return Fail($"无法读取 ZIP 中的工作簿“{entryName}”：{ex.Message}");
            }

            // 只有全部工作表解析/校验成功后才落盘，避免半成品 route.xml。
            var document = BuildRoutingDocument(entryName, sheets);
            byte[] routeXmlBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(RouteXmlCodec.Serialize(document));

            string dcimDirectory = Path.Combine(directory, "DCIM");
            try
            {
                Directory.CreateDirectory(dcimDirectory);
            }
            catch (Exception ex)
            {
                Log(ConversionLogLevel.Warning, $"创建 DCIM 目录失败（继续）：{dcimDirectory}：{ex.Message}");
            }
            foreach (RouteSubstation substation in document.Substations)
            {
                try
                {
                    Directory.CreateDirectory(Path.Combine(dcimDirectory, substation.Name));
                }
                catch (Exception ex)
                {
                    Log(ConversionLogLevel.Warning, $"创建变电站目录失败（继续）：DCIM\\{substation.Name}：{ex.Message}");
                }
            }

            string backupTarget = Path.Combine(directory, Path.GetFileNameWithoutExtension(fullZip) + " - Original.zip");
            try
            {
                File.Copy(fullZip, backupTarget, overwrite: true);
                backupPath = backupTarget;
                Log(ConversionLogLevel.Info, $"已备份原始计划 ZIP：{backupPath}");
            }
            catch (Exception ex)
            {
                Log(ConversionLogLevel.Warning, $"备份原始计划 ZIP 失败（继续）：{backupTarget}：{ex.Message}");
                backupPath = null;
            }

            string routeXmlPath = Path.Combine(directory, "route.xml");
            string tempPath = Path.Combine(directory, ".route.xml." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(tempPath, routeXmlBytes);
                File.Move(tempPath, routeXmlPath, overwrite: true);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return Fail($"无法写入 route.xml：{routeXmlPath}：{ex.Message}");
            }

            string successMessage = $"route.xml 生成成功：{routeXmlPath}";
            Log(ConversionLogLevel.Info, successMessage);
            return new RouteGenerationResult
            {
                Success = true,
                InputZipPath = fullZip,
                RouteXmlPath = routeXmlPath,
                BackupZipPath = backupPath,
                SourceXlsEntryName = entryName,
                Messages = messages.AsReadOnly(),
                ErrorMessage = null
            };
        }
        catch (Exception ex)
        {
            return Fail($"生成 route.xml 失败：{ex.Message}");
        }
    }

    private static RoutingListDocument BuildRoutingDocument(string sourceXlsEntryName, List<PlanSheetData> sheets)
    {
        var document = new RoutingListDocument
        {
            Version = "1.0",
            SourceXls = sourceXlsEntryName
        };
        foreach (PlanSheetData sheet in sheets)
        {
            var substation = new RouteSubstation
            {
                Name = sheet.SheetName,
                Date = sheet.Date,
                Status = sheet.Status
            };
            RouteSubtask? currentSubtask = null;
            RouteUnit? currentUnit = null;
            string? previousSubtaskName = null;
            string? previousUnitName = null;
            foreach (RoutingPlanRow row in sheet.Rows)
            {
                string subtaskName = row.SubtaskName.Trim();
                string unitName = row.UnitName.Trim();
                if (currentSubtask == null || !string.Equals(subtaskName, previousSubtaskName, StringComparison.Ordinal))
                {
                    currentSubtask = new RouteSubtask { Name = subtaskName };
                    substation.Subtasks.Add(currentSubtask);
                    currentUnit = null;
                    previousUnitName = null;
                    previousSubtaskName = subtaskName;
                }
                if (currentUnit == null || !string.Equals(unitName, previousUnitName, StringComparison.Ordinal))
                {
                    currentUnit = new RouteUnit { Name = unitName };
                    currentSubtask.Units.Add(currentUnit);
                    previousUnitName = unitName;
                }
                currentUnit.Devices.Add(new RouteDevice
                {
                    Name = row.DeviceName.Trim(),
                    DeviceId = row.DeviceId.Trim(),
                    Measurepoint = row.MeasurementPart.Trim(),
                    NormalImage = row.NormalInspectionImageName.Trim(),
                    AbnormalImage = row.AbnormalImageName.Trim(),
                    MeasurementPart = row.MeasurementPointId.Trim()
                });
            }
            document.Substations.Add(substation);
        }
        return document;
    }

    /// <summary>ZIP 顶层条目：非空、不含目录分隔符、不是 . 或 ..、不是以 / 结尾的目录项。</summary>
    internal static bool IsTopLevelZipEntryName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0) return false;
        if (name == "." || name == "..") return false;
        return true;
    }
}
