using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ModerBox.Comtrade.FilterWaveform {
    /// <summary>
    /// 滤波器分合闸功能的文件日志。日志写入输出目录下的 logs/yyyy-MM/yyyy-MM-dd.log。
    /// 日志写入失败不会影响正常的处理和导出流程。
    /// </summary>
    public static class FilterWaveformLog {
        private const string OutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}";
        private static readonly object SyncRoot = new();
        private static readonly Dictionary<string, CachedLogger> Loggers = new(StringComparer.Ordinal);

        public static void Information(string targetExcelFile, string message) {
            Write(targetExcelFile, logger => logger.Information("{LogMessage}", message));
        }

        public static void Warning(string targetExcelFile, string message) {
            Write(targetExcelFile, logger => logger.Warning("{LogMessage}", message));
        }

        public static void Error(string targetExcelFile, string message, Exception? exception = null) {
            Write(targetExcelFile, logger => logger.Error(exception, "{LogMessage}", message));
        }

        /// <summary>
        /// 关闭并释放所有已打开的日志文件。
        /// </summary>
        public static void CloseAll() {
            lock (SyncRoot) {
                foreach (var cached in Loggers.Values) {
                    (cached.Logger as IDisposable)?.Dispose();
                }
                Loggers.Clear();
            }
        }

        private static void Write(string targetExcelFile, Action<ILogger> write) {
            try {
                var now = DateTime.Now;
                lock (SyncRoot) {
                    var logger = GetOrCreateLogger(targetExcelFile, now);
                    write(logger);
                }
            } catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"写入滤波器分合闸日志失败: {ex}");
            }
        }

        private static ILogger GetOrCreateLogger(string targetExcelFile, DateTime now) {
            var outputDirectory = GetOutputDirectory(targetExcelFile);
            if (Loggers.TryGetValue(outputDirectory, out var cached)) {
                if (cached.Date == now.Date) {
                    return cached.Logger;
                }

                (cached.Logger as IDisposable)?.Dispose();
                Loggers.Remove(outputDirectory);
            }

            var logDirectory = Path.Combine(outputDirectory, "logs", now.ToString("yyyy-MM"));
            var logFilePath = Path.Combine(logDirectory, $"{now:yyyy-MM-dd}.log");
            Directory.CreateDirectory(logDirectory);

            var logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(
                    logFilePath,
                    outputTemplate: OutputTemplate,
                    encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    shared: true,
                    rollingInterval: RollingInterval.Infinite,
                    fileSizeLimitBytes: null,
                    retainedFileCountLimit: null)
                .CreateLogger();

            Loggers[outputDirectory] = new CachedLogger(now.Date, logger);
            return logger;
        }

        private static string GetOutputDirectory(string targetExcelFile) {
            var outputDirectory = Path.GetDirectoryName(targetExcelFile);
            if (string.IsNullOrWhiteSpace(outputDirectory)) {
                outputDirectory = Path.GetTempPath();
            }
            return Path.GetFullPath(outputDirectory);
        }

        private sealed record CachedLogger(DateTime Date, ILogger Logger);
    }
}
