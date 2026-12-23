using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NPOI.SS.UserModel;
using ModerBox.RoutingConverter.Internal;

namespace ModerBox.RoutingConverter;

public sealed partial class RoutingConverterService
{
    private const string AttachmentRootName = "红外测温检测-附件";

    // ------------------------------------------------------------------ 阶段二

    private DatGenerationResult GenerateDatFilesCore(string directoryPath, IThermalImageReader reader, Func<DateTime> clock)
    {
        var messages = new List<ConversionLogEntry>();
        void Log(ConversionLogLevel level, string message)
            => messages.Add(new ConversionLogEntry(DateTime.Now, level, message));
        var generated = new List<GeneratedDatFile>();
        string fullDirectory = directoryPath ?? string.Empty;
        string? workbookPath = null;
        string? routePath = null;
        string? originalZipPath = null;
        string? outputZipPath = null;

        DatGenerationResult Fail(string error)
        {
            Log(ConversionLogLevel.Error, error);
            return new DatGenerationResult
            {
                Success = false,
                InputDirectoryPath = fullDirectory,
                OutputZipPath = null,
                WorkbookPath = workbookPath,
                RouteXmlPath = routePath,
                OriginalZipPath = originalZipPath,
                GeneratedDatFiles = generated.AsReadOnly(),
                Messages = messages.AsReadOnly(),
                ErrorMessage = error
            };
        }

        try
        {
            if (string.IsNullOrWhiteSpace(directoryPath)) return Fail("未指定巡检目录路径。");
            fullDirectory = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(fullDirectory)) return Fail($"巡检目录不存在：{fullDirectory}");

            string[] topFiles;
            try
            {
                topFiles = Directory.GetFiles(fullDirectory, "*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex)
            {
                return Fail($"无法枚举巡检目录：{fullDirectory}：{ex.Message}");
            }

            // 1) 顶层 route.xml（文件名忽略大小写）
            string? routeFile = topFiles
                .Where(f => string.Equals(Path.GetFileName(f), "route.xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
                .FirstOrDefault();
            if (routeFile == null) return Fail($"巡检目录顶层缺少 route.xml：{fullDirectory}");
            routePath = Path.GetFullPath(routeFile);
            RoutingListDocument document;
            try
            {
                document = RouteXmlCodec.Load(routePath);
            }
            catch (RouteXmlFormatException ex)
            {
                return Fail($"解析 route.xml 失败（{Path.GetFileName(routePath)}）：{ex.Message}");
            }
            catch (Exception ex)
            {
                return Fail($"读取 route.xml 失败（{Path.GetFileName(routePath)}）：{ex.Message}");
            }
            Log(ConversionLogLevel.Info, $"使用 route.xml：{routePath}");

            // 2) 顶层包含 original（忽略大小写）的第一个 .zip（按文件名序数排序保证确定性）
            string? originalFile = topFiles
                .Where(f =>
                {
                    string name = Path.GetFileName(f);
                    return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                        && name.IndexOf("original", StringComparison.OrdinalIgnoreCase) >= 0;
                })
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => Path.GetFileName(f), StringComparer.Ordinal)
                .FirstOrDefault();
            if (originalFile == null) return Fail($"巡检目录顶层缺少文件名包含 Original 的原始计划 ZIP：{fullDirectory}");
            originalZipPath = Path.GetFullPath(originalFile);

            byte[] xlsBytes;
            string xlsEntryName;
            try
            {
                using var fs = new FileStream(originalZipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: CodePageEncoding.Gbk);
                ZipArchiveEntry? entry = null;
                foreach (ZipArchiveEntry candidate in archive.Entries)
                {
                    if (!IsTopLevelZipEntryName(candidate.FullName)) continue;
                    if (!candidate.FullName.EndsWith(".xls", StringComparison.OrdinalIgnoreCase)) continue;
                    entry = candidate;
                    break;
                }
                if (entry == null) return Fail($"原始计划 ZIP 顶层未找到 .xls 工作簿：{Path.GetFileName(originalZipPath)}");
                xlsEntryName = entry.FullName;
                using Stream entryStream = entry.Open();
                using var buffer = new MemoryStream();
                entryStream.CopyTo(buffer);
                xlsBytes = buffer.ToArray();
            }
            catch (InvalidDataException ex)
            {
                return Fail($"读取原始计划 ZIP 失败（文件损坏或不是有效 ZIP）：{originalZipPath}：{ex.Message}");
            }
            catch (Exception ex)
            {
                return Fail($"读取原始计划 ZIP 失败：{originalZipPath}：{ex.Message}");
            }

            // 3) 原样提取内嵌 XLS 到巡检目录，覆盖同名文件
            workbookPath = Path.Combine(fullDirectory, xlsEntryName);
            try
            {
                File.WriteAllBytes(workbookPath, xlsBytes);
            }
            catch (Exception ex)
            {
                return Fail($"提取原始工作簿失败（{xlsEntryName}）：{ex.Message}");
            }
            Log(ConversionLogLevel.Info, $"已提取原始计划工作簿：{workbookPath}");

            // 4) 打开工作簿并在内存中处理各 SD卡 变电站
            IWorkbook workbook;
            var workbookStream = new MemoryStream(xlsBytes, writable: false);
            try
            {
                workbook = WorkbookFactory.Create(workbookStream, false);
            }
            catch (Exception ex)
            {
                try { workbookStream.Dispose(); } catch { }
                return Fail($"无法打开原始工作簿“{xlsEntryName}”：{ex.Message}");
            }

            try
            {
                var accessor = new WorkbookTextAccessor(workbook);
                bool modified = false;
                foreach (RouteSubstation substation in document.Substations ?? new List<RouteSubstation>())
                {
                    string status = substation.Status ?? string.Empty;
                    if (!string.Equals(status.Trim(), "SD卡", StringComparison.Ordinal))
                    {
                        Log(ConversionLogLevel.Info, $"变电站“{substation.Name}”状态不是 SD卡（{status}），跳过。");
                        continue;
                    }

                    ISheet? sheet = RoutingPlanWorkbook.FindSheetByName(workbook, substation.Name ?? string.Empty);
                    if (sheet == null)
                    {
                        Log(ConversionLogLevel.Warning, $"工作簿中找不到工作表“{substation.Name}”，已跳过该变电站。");
                        continue;
                    }

                    PlanSheetData sheetData;
                    try
                    {
                        sheetData = RoutingPlanWorkbook.ReadSheet(workbook, sheet, accessor);
                    }
                    catch (RoutingPlanFormatException ex)
                    {
                        return Fail("解析原始计划行失败：" + ex.Message);
                    }
                    catch (Exception ex)
                    {
                        return Fail($"读取工作表“{substation.Name}”的原始计划行失败：{ex.Message}");
                    }

                    if (sheetData.Rows.Count == 0)
                    {
                        Log(ConversionLogLevel.Warning, $"工作表“{substation.Name}”没有原始计划行，已跳过该变电站。");
                        continue;
                    }
                    string substationId = sheetData.SubstationId;
                    List<RoutingPlanRow> originalRows = sheetData.Rows;
                    var appended = new List<RoutingPlanRow>();
                    var usedRowIndexes = new HashSet<int>();
                    int deviceTotal = 0;
                    int matchedDevices = 0;
                    int skippedDevices = 0;

                    foreach (RouteSubtask subtask in substation.Subtasks ?? new List<RouteSubtask>())
                    {
                        foreach (RouteUnit unit in subtask.Units ?? new List<RouteUnit>())
                        {
                            foreach (RouteDevice device in unit.Devices ?? new List<RouteDevice>())
                            {
                                deviceTotal++;
                                int rowIndex = FindMatchingRowIndex(originalRows, device, subtask, unit, usedRowIndexes);
                                if (rowIndex < 0)
                                {
                                    skippedDevices++;
                                    Log(ConversionLogLevel.Warning, $"未找到设备“{device.Name}”（measurepoint={device.Measurepoint}，MeasurementPart={device.MeasurementPart}）对应的原始计划行，已跳过。");
                                    continue;
                                }
                                usedRowIndexes.Add(rowIndex);
                                matchedDevices++;
                                RoutingPlanRow original = originalRows[rowIndex];
                                RoutingPlanRow copy = original.Clone();
                                bool hasAbnormal = !string.IsNullOrEmpty(device.AbnormalImage);
                                bool hasNormal = !string.IsNullOrEmpty(device.NormalImage);
                                copy.Result = hasAbnormal ? "异常" : "正常";

                                if (hasNormal)
                                {
                                    copy.NormalInspectionImageName = device.NormalImage;
                                    GeneratedDatFile? dat = TryGenerateDat(
                                        fullDirectory, substation, device, original, device.NormalImage, false,
                                        substationId, reader, clock, generated, Log);
                                    copy.NormalInspectionImageDataFile = dat != null ? dat.DatFileName : string.Empty;
                                }
                                if (hasAbnormal)
                                {
                                    copy.AbnormalImageName = device.AbnormalImage;
                                    GeneratedDatFile? dat = TryGenerateDat(
                                        fullDirectory, substation, device, original, device.AbnormalImage, true,
                                        substationId, reader, clock, generated, Log);
                                    copy.AbnormalImageDataFile = dat != null ? dat.DatFileName : string.Empty;
                                }
                                if (!hasNormal && !hasAbnormal) continue;
                                appended.Add(copy);
                            }
                        }
                    }

                    // 异常传播：按 copy.H（Trim + 小写）分组，组内任一副本 N 非空 → 该组所有副本 X=异常
                    var groups = new Dictionary<string, List<RoutingPlanRow>>(StringComparer.Ordinal);
                    foreach (RoutingPlanRow copy in appended)
                    {
                        string key = copy.MeasurementPointId.Trim().ToLowerInvariant();
                        if (!groups.TryGetValue(key, out List<RoutingPlanRow>? group))
                        {
                            group = new List<RoutingPlanRow>();
                            groups.Add(key, group);
                        }
                        group.Add(copy);
                    }
                    foreach (List<RoutingPlanRow> group in groups.Values)
                    {
                        if (group.Any(c => !string.IsNullOrEmpty(c.AbnormalImageName)))
                        {
                            foreach (RoutingPlanRow copy in group) copy.Result = "异常";
                        }
                    }

                    // 最终行集合 = 工作簿原始行（行序）+ 追加副本，按原始 RowNumber 稳定升序
                    var finalRows = new List<RoutingPlanRow>(originalRows.Count + appended.Count);
                    finalRows.AddRange(originalRows);
                    finalRows.AddRange(appended);
                    List<RoutingPlanRow> sortedRows = finalRows.OrderBy(r => r.RowNumber).ToList();
                    if (!sortedRows.Any(r => r.RowNumber > 0))
                    {
                        int sheetIndex = RoutingPlanWorkbook.GetSheetIndex(workbook, sheet);
                        if (sheetIndex >= 0)
                        {
                            workbook.RemoveSheetAt(sheetIndex);
                            modified = true;
                            Log(ConversionLogLevel.Warning, $"工作表“{substation.Name}”没有 RowNumber>0 的行，已删除该工作表。");
                        }
                        continue;
                    }

                    try
                    {
                        // 清除 A:AC 从第 7 行到 B 列首个空行（至少覆盖旧数据终止行）的旧数据区，保留前 6 行
                        int clearEnd = ComputeClearEndRowIndex(sheet, accessor, originalRows.Count);
                        for (int rowIndex = RoutingPlanWorkbook.DataStartRowIndex; rowIndex <= clearEnd; rowIndex++)
                        {
                            IRow? row = sheet.GetRow(rowIndex);
                            if (row == null) continue;
                            for (int column = 0; column < RoutingPlanRow.ColumnCount; column++)
                            {
                                ICell? cell = row.GetCell(column);
                                if (cell != null) row.RemoveCell(cell);
                            }
                        }
                        // 从第 7 行起按最终行集合写回 A:AC 全部 29 列字符串值
                        for (int i = 0; i < sortedRows.Count; i++)
                        {
                            int rowIndex = RoutingPlanWorkbook.DataStartRowIndex + i;
                            IRow row = sheet.GetRow(rowIndex) ?? sheet.CreateRow(rowIndex);
                            RoutingPlanRow data = sortedRows[i];
                            for (int column = 0; column < RoutingPlanRow.ColumnCount; column++)
                            {
                                ICell cell = row.GetCell(column) ?? row.CreateCell(column);
                                cell.SetCellValue(data[column] ?? string.Empty);
                            }
                        }
                        // AC4 = 当前变电站状态原文
                        IRow headerRow = sheet.GetRow(3) ?? sheet.CreateRow(3);
                        ICell statusCell = headerRow.GetCell(28) ?? headerRow.CreateCell(28);
                        statusCell.SetCellValue(status);
                        modified = true;
                        Log(ConversionLogLevel.Info, $"已回填工作表“{substation.Name}”：设备 {deviceTotal}，匹配 {matchedDevices}，跳过 {skippedDevices}，最终行 {sortedRows.Count}。");
                    }
                    catch (Exception ex)
                    {
                        return Fail($"写工作簿失败（{xlsEntryName}）：{ex.Message}");
                    }
                }

                if (modified)
                {
                    try
                    {
                        using var output = new FileStream(workbookPath, FileMode.Create, FileAccess.Write, FileShare.None);
                        workbook.Write(output, true);
                        output.Flush();
                    }
                    catch (Exception ex)
                    {
                        return Fail($"写工作簿失败（{xlsEntryName}）：{ex.Message}");
                    }
                }
                else
                {
                    Log(ConversionLogLevel.Info, "没有需要回填的 SD卡变电站，工作簿保持原样。");
                }
            }
            finally
            {
                try { (workbook as IDisposable)?.Dispose(); } catch { }
                try { workbookStream.Dispose(); } catch { }
            }

            // 5) 输出 ZIP：<工作簿文件名去扩展名>.zip，覆盖同名旧文件（临时文件 + 原子替换）
            string outputZipName = Path.GetFileNameWithoutExtension(xlsEntryName) + ".zip";
            string outputZipCandidate = Path.Combine(fullDirectory, outputZipName);
            string tempZipPath = Path.Combine(fullDirectory, "." + outputZipName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fileStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: CodePageEncoding.Gbk))
                {
                    byte[] routeBytes = File.ReadAllBytes(routePath);
                    AddZipEntry(archive, "route.xml", routeBytes);
                    byte[] workbookBytes = File.ReadAllBytes(workbookPath);
                    AddZipEntry(archive, xlsEntryName, workbookBytes);
                    var usedEntryNames = new HashSet<string>(StringComparer.Ordinal) { "route.xml", xlsEntryName };

                    foreach (RouteSubstation substation in document.Substations ?? new List<RouteSubstation>())
                    {
                        string substationName = substation.Name ?? string.Empty;
                        string logicalDirectory = Path.Combine(fullDirectory, "DCIM", substationName);
                        string? actualDirectory = PathEncodingFallback.ResolveExistingDirectory(logicalDirectory);
                        if (actualDirectory == null)
                        {
                            Log(ConversionLogLevel.Warning, $"未找到附件目录 DCIM\\{substationName}（含 GBK/CP852 乱码回退），已跳过该变电站附件。");
                            continue;
                        }
                        string[] attachmentFiles;
                        try
                        {
                            attachmentFiles = Directory.GetFiles(actualDirectory, "*", SearchOption.TopDirectoryOnly);
                        }
                        catch (Exception ex)
                        {
                            Log(ConversionLogLevel.Warning, $"枚举附件目录失败，已跳过（{actualDirectory}）：{ex.Message}");
                            continue;
                        }
                        Array.Sort(attachmentFiles, StringComparer.OrdinalIgnoreCase);
                        foreach (string attachmentFile in attachmentFiles)
                        {
                            string fileName = Path.GetFileName(attachmentFile);
                            string entryName = $"{AttachmentRootName}/{substationName}/{fileName}";
                            if (!usedEntryNames.Add(entryName))
                            {
                                Log(ConversionLogLevel.Warning, $"ZIP 条目名重复，已跳过附件：{entryName}");
                                continue;
                            }
                            byte[] data;
                            try
                            {
                                data = File.ReadAllBytes(attachmentFile);
                            }
                            catch (Exception ex)
                            {
                                usedEntryNames.Remove(entryName);
                                Log(ConversionLogLevel.Warning, $"读取附件文件失败，已跳过（{attachmentFile}）：{ex.Message}");
                                continue;
                            }
                            AddZipEntry(archive, entryName, data);
                            Log(ConversionLogLevel.Info, $"已加入附件：{entryName}");
                        }
                    }
                }
                File.Move(tempZipPath, outputZipCandidate, overwrite: true);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); } catch { }
                return Fail($"生成结果 ZIP 失败（{outputZipName}）：{ex.Message}");
            }

            outputZipPath = Path.GetFullPath(outputZipCandidate);
            Log(ConversionLogLevel.Info, $"结果 ZIP 生成成功：{outputZipPath}");
            return new DatGenerationResult
            {
                Success = true,
                InputDirectoryPath = fullDirectory,
                OutputZipPath = outputZipPath,
                WorkbookPath = workbookPath,
                RouteXmlPath = routePath,
                OriginalZipPath = originalZipPath,
                GeneratedDatFiles = generated.AsReadOnly(),
                Messages = messages.AsReadOnly(),
                ErrorMessage = null
            };
        }
        catch (Exception ex)
        {
            return Fail($"生成 .DAT 文件失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 在原始计划行中为设备找匹配行：优先 H 列 Trim 后等于 Device.MeasurementPart（Trim 后），
    /// 否则回退 C==Device.name、J==Device.measurepoint、F==Subtask.name、B==Unit.name（两侧均 Trim 后精确比较，区分大小写）。
    /// 同等条件下优先尚未被前面的设备使用的行（按键取第一条）；若全部已使用则允许复用第一条。
    /// </summary>
    private static int FindMatchingRowIndex(List<RoutingPlanRow> rows, RouteDevice device, RouteSubtask subtask, RouteUnit unit, HashSet<int> usedRowIndexes)
    {
        string part = (device.MeasurementPart ?? string.Empty).Trim();
        string deviceName = (device.Name ?? string.Empty).Trim();
        string measurepoint = (device.Measurepoint ?? string.Empty).Trim();
        string subtaskName = (subtask.Name ?? string.Empty).Trim();
        string unitName = (unit.Name ?? string.Empty).Trim();
        int primaryAny = -1, primaryUnused = -1, fallbackAny = -1, fallbackUnused = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            RoutingPlanRow row = rows[i];
            bool primary = string.Equals(row.MeasurementPointId.Trim(), part, StringComparison.Ordinal);
            if (primary)
            {
                if (primaryAny < 0) primaryAny = i;
                if (primaryUnused < 0 && !usedRowIndexes.Contains(i)) primaryUnused = i;
            }
            bool fallback = string.Equals(row.DeviceName.Trim(), deviceName, StringComparison.Ordinal)
                && string.Equals(row.MeasurementPart.Trim(), measurepoint, StringComparison.Ordinal)
                && string.Equals(row.SubtaskName.Trim(), subtaskName, StringComparison.Ordinal)
                && string.Equals(row.UnitName.Trim(), unitName, StringComparison.Ordinal);
            if (fallback)
            {
                if (fallbackAny < 0) fallbackAny = i;
                if (fallbackUnused < 0 && !usedRowIndexes.Contains(i)) fallbackUnused = i;
            }
        }
        if (primaryUnused >= 0) return primaryUnused;
        if (primaryAny >= 0) return primaryAny;
        if (fallbackUnused >= 0) return fallbackUnused;
        return fallbackAny;
    }

    /// <summary>数据区清理的 0 基终止行：取旧数据终止行（6+原始行数）与 B 列首个 Trim 后为空的行中的较大者。</summary>
    private static int ComputeClearEndRowIndex(ISheet sheet, WorkbookTextAccessor accessor, int originalRowCount)
    {
        int oldDataEnd = RoutingPlanWorkbook.DataStartRowIndex + originalRowCount;
        int firstBlankB = RoutingPlanWorkbook.DataStartRowIndex;
        int lastRow = 0;
        try { lastRow = sheet.LastRowNum; } catch { lastRow = oldDataEnd; }
        while (firstBlankB <= lastRow)
        {
            if (sheet.GetRow(firstBlankB) == null) break;
            if (string.IsNullOrWhiteSpace(accessor.GetText(sheet, firstBlankB, RoutingPlanWorkbook.IndexB))) break;
            firstBlankB++;
        }
        return Math.Max(oldDataEnd, firstBlankB);
    }

    private static GeneratedDatFile? TryGenerateDat(
        string fullDirectory,
        RouteSubstation substation,
        RouteDevice device,
        RoutingPlanRow originalRow,
        string imageName,
        bool isAbnormalImage,
        string substationId,
        IThermalImageReader reader,
        Func<DateTime> clock,
        List<GeneratedDatFile> generated,
        Action<ConversionLogLevel, string> log)
    {
        string substationName = substation.Name ?? string.Empty;
        string logicalPath = Path.Combine(fullDirectory, "DCIM", substationName, imageName);
        string? sourcePath = PathEncodingFallback.ResolveExistingFile(logicalPath);
        if (sourcePath == null)
        {
            log(ConversionLogLevel.Warning, $"找不到热像图：{logicalPath}（已尝试直接路径及 GBK/CP852 转码回退），已跳过该 .dat。");
            return null;
        }
        string? imageDirectory = Path.GetDirectoryName(sourcePath);
        if (string.IsNullOrEmpty(imageDirectory))
        {
            log(ConversionLogLevel.Warning, $"无法确定热像图目录：{sourcePath}，已跳过该 .dat。");
            return null;
        }
        string datPath = Path.Combine(imageDirectory, Path.GetFileNameWithoutExtension(sourcePath) + ".dat");
        try
        {
            ThermalImageSnapshot snapshot = reader.Read(sourcePath);
            if (snapshot == null) throw new InvalidOperationException("热像读取器返回了 null 快照。");
            var request = new DatCompositionRequest
            {
                SubstationName = substationName,
                SubstationId = substationId,
                DeviceName = device.Name ?? string.Empty,
                DeviceId = originalRow.DeviceId,
                OriginalDeviceName = originalRow.DeviceName,
                OriginalMeasurementPart = originalRow.MeasurementPart,
                MeasurementPointId = originalRow.MeasurementPointId,
                Measurepoint = device.Measurepoint ?? string.Empty,
                AbnormalImageName = device.AbnormalImage ?? string.Empty,
                ThermalImage = snapshot
            };
            DateTime generatedAt = clock();
            DatFileComposer.Write(request, datPath, generatedAt);
            string datFileName = Path.GetFileName(datPath);
            var record = new GeneratedDatFile
            {
                SubstationName = substationName,
                DeviceName = device.Name ?? string.Empty,
                ImageName = imageName,
                ImagePath = sourcePath,
                DatPath = Path.GetFullPath(datPath),
                DatFileName = datFileName,
                IsAbnormalImage = isAbnormalImage
            };
            generated.Add(record);
            log(ConversionLogLevel.Info, $"已生成 .dat：{record.DatPath}");
            return record;
        }
        catch (Exception ex)
        {
            log(ConversionLogLevel.Warning, $"无法生成 .dat（热像图 {sourcePath}）：{ex.Message}，已跳过该图。");
            return null;
        }
    }

    private static void AddZipEntry(ZipArchive archive, string entryName, byte[] data)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }
}
