using ClosedXML.Excel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModerBox.Comtrade.FilterWaveform;
using ModerBox.Comtrade.FilterWaveform.Storage;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ModerBox.Comtrade.FilterWaveform.Test;

[TestClass]
public class FilterWaveformLogTests
{
    [TestMethod]
    public void FilterWaveformLog_Error_WritesToYearMonthFolderAndDailyFile()
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"filterwaveform_log_{Guid.NewGuid():N}");
        Directory.CreateDirectory(outputDirectory);
        var targetExcel = Path.Combine(outputDirectory, "result.xlsx");

        try
        {
            var now = DateTime.Now;
            FilterWaveformLog.Error(targetExcel, "测试导出失败", new IOException("文件被占用"));
            FilterWaveformLog.CloseAll();

            var logFile = Path.Combine(outputDirectory, "logs", now.ToString("yyyy-MM"), $"{now:yyyy-MM-dd}.log");
            Assert.IsTrue(File.Exists(logFile), $"日志文件不存在: {logFile}");
            var content = File.ReadAllText(logFile);
            StringAssert.Contains(content, "[ERR]");
            StringAssert.Contains(content, "测试导出失败");
            StringAssert.Contains(content, "文件被占用");
        }
        finally
        {
            FilterWaveformLog.CloseAll();
            if (Directory.Exists(outputDirectory))
            {
                Directory.Delete(outputDirectory, true);
            }
        }
    }

    [TestMethod]
    public async Task ExecuteToExcelWithSqliteAsync_WhenTargetExcelLocked_UpdatesSqliteLogsAndRecoversAfterUnlock()
    {
        var testRoot = Path.Combine(Path.GetTempPath(), $"filterwaveform_excel_lock_{Guid.NewGuid():N}");
        var sourceFolder = Path.Combine(testRoot, "source");
        var outputFolder = Path.Combine(testRoot, "output");
        var targetExcel = Path.Combine(outputFolder, "result.xlsx");
        var sqlitePath = Path.Combine(outputFolder, "result.sqlite");

        try
        {
            Directory.CreateDirectory(sourceFolder);
            Directory.CreateDirectory(outputFolder);

            var testDataFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TestData");
            File.Copy(Path.Combine(testDataFolder, "滤波器分闸波形.cfg"), Path.Combine(sourceFolder, "滤波器分闸波形.cfg"));
            File.Copy(Path.Combine(testDataFolder, "滤波器分闸波形.dat"), Path.Combine(sourceFolder, "滤波器分闸波形.dat"));

            await using (var lockedExcel = new FileStream(targetExcel, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
            {
                var exception = await Assert.ThrowsExceptionAsync<FilterWaveformExcelExportException>(
                    () => FilterWaveformStreamingFacade.ExecuteToExcelWithSqliteAsync(sourceFolder, targetExcel, true, 1, 1));
                StringAssert.Contains(exception.Message, "数据已保存到 SQLite");
            }

            using (var db = FilterWaveformResultDbContext.Create(sqlitePath))
            {
                Assert.IsTrue(db.ProcessedFiles.Any(), "Excel 被占用时 SQLite 应已更新");
            }

            FilterWaveformLog.CloseAll();
            var logFile = Directory.GetFiles(Path.Combine(outputFolder, "logs"), "*.log", SearchOption.AllDirectories).Single();
            StringAssert.Contains(File.ReadAllText(logFile), "导出 Excel 失败");

            await FilterWaveformStreamingFacade.ExecuteToExcelWithSqliteAsync(sourceFolder, targetExcel, true, 1, 1);

            Assert.IsTrue(new FileInfo(targetExcel).Length > 0, "Excel 解锁后应从 SQLite 重新导出");
            using var workbook = new XLWorkbook(targetExcel);
            Assert.IsTrue(workbook.Worksheets.Count > 0);
        }
        finally
        {
            FilterWaveformLog.CloseAll();
            if (Directory.Exists(testRoot))
            {
                Directory.Delete(testRoot, true);
            }
        }
    }
}
