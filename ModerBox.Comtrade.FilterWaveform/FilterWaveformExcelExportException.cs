using System;

namespace ModerBox.Comtrade.FilterWaveform {
    /// <summary>
    /// SQLite 已经更新成功，但把结果导出到目标 Excel 时失败（例如目标文件正被 Excel 占用）。
    /// </summary>
    public sealed class FilterWaveformExcelExportException : Exception {
        public FilterWaveformExcelExportException(string targetExcelFile, string sqlitePath, Exception innerException)
            : base("数据已保存到 SQLite，但目标 Excel 正被占用或无法写入，关闭占用后请重试导出。", innerException) {
            TargetExcelFile = targetExcelFile;
            SqlitePath = sqlitePath;
        }

        public string TargetExcelFile { get; }

        public string SqlitePath { get; }
    }
}
