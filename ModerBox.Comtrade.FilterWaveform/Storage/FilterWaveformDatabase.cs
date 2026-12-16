using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ModerBox.Comtrade.FilterWaveform.Storage {
    /// <summary>
    /// 滤波器波形结果 SQLite 访问层。直接使用 Microsoft.Data.Sqlite，避免 EF Core 在 NativeAOT 下动态生成模型。
    /// </summary>
    public sealed class FilterWaveformDatabase : IDisposable {
        private const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFF";
        private const string ResultColumns = "\"Id\", \"Name\", \"Time\", \"SwitchType\", \"WorkType\", \"PhaseATimeInterval\", \"PhaseBTimeInterval\", \"PhaseCTimeInterval\", \"PhaseAVoltageZeroCrossingDiff\", \"PhaseBVoltageZeroCrossingDiff\", \"PhaseCVoltageZeroCrossingDiff\", \"PhaseAClosingResistorDurationMs\", \"PhaseBClosingResistorDurationMs\", \"PhaseCClosingResistorDurationMs\", \"PhaseAHasArcReignition\", \"PhaseBHasArcReignition\", \"PhaseCHasArcReignition\", \"ImagePath\", \"SourceCfgPath\"";
        private readonly string _dbPath;
        private SqliteConnection? _connection;
        private SqliteTransaction? _transaction;

        public FilterWaveformDatabase(string dbPath) {
            _dbPath = dbPath;
        }

        public string DbPath => _dbPath;

        private SqliteConnection Connection {
            get {
                if (_connection is null) {
                    var builder = new SqliteConnectionStringBuilder {
                        DataSource = _dbPath,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false
                    };
                    var connection = new SqliteConnection(builder.ConnectionString);
                    connection.Open();
                    _connection = connection;
                }

                return _connection;
            }
        }

        private SqliteCommand CreateCommand(string sql) {
            var command = Connection.CreateCommand();
            command.Transaction = _transaction;
            command.CommandText = sql;
            return command;
        }

        internal SqliteCommand CreateProbeCommand(string sql) => CreateCommand(sql);

        public void BeginTransaction() {
            if (_transaction is not null) {
                throw new InvalidOperationException("A transaction is already active.");
            }
            _transaction = Connection.BeginTransaction();
        }

        public void CommitTransaction() {
            if (_transaction is null) {
                return;
            }
            try {
                _transaction.Commit();
            } finally {
                _transaction.Dispose();
                _transaction = null;
            }
        }

        public void RollbackTransaction() {
            if (_transaction is null) {
                return;
            }
            try {
                _transaction.Rollback();
            } finally {
                _transaction.Dispose();
                _transaction = null;
            }
        }

        public void EnsureCreated() {
            using var command = CreateCommand("""
                CREATE TABLE IF NOT EXISTS "filter_waveform_processed_files" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_filter_waveform_processed_files" PRIMARY KEY AUTOINCREMENT,
                    "CfgPath" TEXT NOT NULL,
                    "FirstSeenUtc" TEXT NOT NULL,
                    "LastUpdatedUtc" TEXT NOT NULL,
                    "Status" INTEGER NOT NULL,
                    "Note" TEXT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_filter_waveform_processed_files_CfgPath" ON "filter_waveform_processed_files" ("CfgPath");
                CREATE INDEX IF NOT EXISTS "IX_filter_waveform_processed_files_LastUpdatedUtc" ON "filter_waveform_processed_files" ("LastUpdatedUtc");
                CREATE TABLE IF NOT EXISTS "filter_waveform_results" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_filter_waveform_results" PRIMARY KEY AUTOINCREMENT,
                    "Name" TEXT NOT NULL,
                    "Time" TEXT NOT NULL,
                    "SwitchType" INTEGER NOT NULL,
                    "WorkType" INTEGER NOT NULL,
                    "PhaseATimeInterval" REAL NOT NULL,
                    "PhaseBTimeInterval" REAL NOT NULL,
                    "PhaseCTimeInterval" REAL NOT NULL,
                    "PhaseAVoltageZeroCrossingDiff" REAL NOT NULL,
                    "PhaseBVoltageZeroCrossingDiff" REAL NOT NULL,
                    "PhaseCVoltageZeroCrossingDiff" REAL NOT NULL,
                    "PhaseAClosingResistorDurationMs" REAL NOT NULL,
                    "PhaseBClosingResistorDurationMs" REAL NOT NULL,
                    "PhaseCClosingResistorDurationMs" REAL NOT NULL,
                    "PhaseAHasArcReignition" INTEGER NOT NULL,
                    "PhaseBHasArcReignition" INTEGER NOT NULL,
                    "PhaseCHasArcReignition" INTEGER NOT NULL,
                    "ImagePath" TEXT NULL,
                    "SourceCfgPath" TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS "IX_filter_waveform_results_Name" ON "filter_waveform_results" ("Name");
                CREATE INDEX IF NOT EXISTS "IX_filter_waveform_results_Time" ON "filter_waveform_results" ("Time");
                """);
            command.ExecuteNonQuery();
        }

        public void EnsureCompatibleSchema() {
            using (var command = CreateCommand("SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'filter_waveform_results' LIMIT 1")) {
                if (command.ExecuteScalar() is null) {
                    return;
                }
            }

            var columns = GetColumns("filter_waveform_results");
            AddColumnIfMissing(columns, "PhaseAHasArcReignition", "INTEGER NOT NULL DEFAULT 0");
            AddColumnIfMissing(columns, "PhaseBHasArcReignition", "INTEGER NOT NULL DEFAULT 0");
            AddColumnIfMissing(columns, "PhaseCHasArcReignition", "INTEGER NOT NULL DEFAULT 0");
        }

        private HashSet<string> GetColumns(string tableName) {
            using var command = CreateCommand($"PRAGMA table_info(\"{tableName}\")");
            using var reader = command.ExecuteReader();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read()) {
                columns.Add(reader.GetString(1));
            }
            return columns;
        }

        private void AddColumnIfMissing(HashSet<string> columns, string columnName, string columnDefinition) {
            if (columns.Contains(columnName)) {
                return;
            }

            using var command = CreateCommand($"ALTER TABLE \"filter_waveform_results\" ADD COLUMN \"{columnName}\" {columnDefinition}");
            command.ExecuteNonQuery();
            columns.Add(columnName);
        }

        internal HashSet<string> GetResultTableColumns() => GetColumns("filter_waveform_results");

        public void AddResult(FilterWaveformResultEntity entity) {
            using var command = CreateCommand("""
                INSERT INTO "filter_waveform_results" (
                    "Name", "Time", "SwitchType", "WorkType",
                    "PhaseATimeInterval", "PhaseBTimeInterval", "PhaseCTimeInterval",
                    "PhaseAVoltageZeroCrossingDiff", "PhaseBVoltageZeroCrossingDiff", "PhaseCVoltageZeroCrossingDiff",
                    "PhaseAClosingResistorDurationMs", "PhaseBClosingResistorDurationMs", "PhaseCClosingResistorDurationMs",
                    "PhaseAHasArcReignition", "PhaseBHasArcReignition", "PhaseCHasArcReignition",
                    "ImagePath", "SourceCfgPath")
                VALUES (
                    $name, $time, $switchType, $workType,
                    $phaseATime, $phaseBTime, $phaseCTime,
                    $phaseAZero, $phaseBZero, $phaseCZero,
                    $phaseAResistor, $phaseBResistor, $phaseCResistor,
                    $phaseAArc, $phaseBArc, $phaseCArc,
                    $imagePath, $sourceCfgPath);
                """);
            command.Parameters.AddWithValue("$name", entity.Name ?? string.Empty);
            command.Parameters.AddWithValue("$time", FormatDateTime(entity.Time));
            command.Parameters.AddWithValue("$switchType", (int)entity.SwitchType);
            command.Parameters.AddWithValue("$workType", (int)entity.WorkType);
            command.Parameters.AddWithValue("$phaseATime", entity.PhaseATimeInterval);
            command.Parameters.AddWithValue("$phaseBTime", entity.PhaseBTimeInterval);
            command.Parameters.AddWithValue("$phaseCTime", entity.PhaseCTimeInterval);
            command.Parameters.AddWithValue("$phaseAZero", entity.PhaseAVoltageZeroCrossingDiff);
            command.Parameters.AddWithValue("$phaseBZero", entity.PhaseBVoltageZeroCrossingDiff);
            command.Parameters.AddWithValue("$phaseCZero", entity.PhaseCVoltageZeroCrossingDiff);
            command.Parameters.AddWithValue("$phaseAResistor", entity.PhaseAClosingResistorDurationMs);
            command.Parameters.AddWithValue("$phaseBResistor", entity.PhaseBClosingResistorDurationMs);
            command.Parameters.AddWithValue("$phaseCResistor", entity.PhaseCClosingResistorDurationMs);
            command.Parameters.AddWithValue("$phaseAArc", entity.PhaseAHasArcReignition ? 1 : 0);
            command.Parameters.AddWithValue("$phaseBArc", entity.PhaseBHasArcReignition ? 1 : 0);
            command.Parameters.AddWithValue("$phaseCArc", entity.PhaseCHasArcReignition ? 1 : 0);
            command.Parameters.AddWithValue("$imagePath", (object?)entity.ImagePath ?? DBNull.Value);
            command.Parameters.AddWithValue("$sourceCfgPath", (object?)entity.SourceCfgPath ?? DBNull.Value);
            command.ExecuteNonQuery();

            command.Parameters.Clear();
            command.CommandText = "SELECT last_insert_rowid()";
            entity.Id = Convert.ToInt32(command.ExecuteScalar());
        }

        public void AddProcessed(ProcessedComtradeFileEntity entity) {
            using var command = CreateCommand("""
                INSERT INTO "filter_waveform_processed_files" ("CfgPath", "FirstSeenUtc", "LastUpdatedUtc", "Status", "Note")
                VALUES ($cfgPath, $firstSeen, $lastUpdated, $status, $note);
                """);
            BindProcessed(command, entity);
            command.ExecuteNonQuery();

            command.Parameters.Clear();
            command.CommandText = "SELECT last_insert_rowid()";
            entity.Id = Convert.ToInt32(command.ExecuteScalar());
        }

        public void UpsertProcessed(ProcessedComtradeFileEntity entity) {
            using var command = CreateCommand("""
                INSERT INTO "filter_waveform_processed_files" ("CfgPath", "FirstSeenUtc", "LastUpdatedUtc", "Status", "Note")
                VALUES ($cfgPath, $firstSeen, $lastUpdated, $status, $note)
                ON CONFLICT("CfgPath") DO UPDATE SET
                    "LastUpdatedUtc" = excluded."LastUpdatedUtc",
                    "Status" = excluded."Status",
                    "Note" = excluded."Note";
                """);
            BindProcessed(command, entity);
            command.ExecuteNonQuery();
        }

        private static void BindProcessed(SqliteCommand command, ProcessedComtradeFileEntity entity) {
            command.Parameters.AddWithValue("$cfgPath", entity.CfgPath ?? string.Empty);
            command.Parameters.AddWithValue("$firstSeen", FormatDateTime(entity.FirstSeenUtc));
            command.Parameters.AddWithValue("$lastUpdated", FormatDateTime(entity.LastUpdatedUtc));
            command.Parameters.AddWithValue("$status", (int)entity.Status);
            command.Parameters.AddWithValue("$note", (object?)entity.Note ?? DBNull.Value);
        }

        public List<ProcessedComtradeFileEntity> GetProcessedFiles() {
            using var command = CreateCommand("""
                SELECT "Id", "CfgPath", "FirstSeenUtc", "LastUpdatedUtc", "Status", "Note"
                FROM "filter_waveform_processed_files";
                """);
            using var reader = command.ExecuteReader();
            var result = new List<ProcessedComtradeFileEntity>();
            while (reader.Read()) {
                result.Add(new ProcessedComtradeFileEntity {
                    Id = reader.GetInt32(0),
                    CfgPath = reader.GetString(1),
                    FirstSeenUtc = ParseDateTime(reader.GetString(2)),
                    LastUpdatedUtc = ParseDateTime(reader.GetString(3)),
                    Status = (ProcessedComtradeFileStatus)reader.GetInt32(4),
                    Note = reader.IsDBNull(5) ? null : reader.GetString(5)
                });
            }
            return result;
        }

        public List<FilterWaveformResultEntity> GetResults() {
            return QueryResults(null, null, orderByTimeAndName: false);
        }

        public List<FilterWaveformResultEntity> GetResultsOrderedByTimeAndName() {
            return QueryResults(null, null, orderByTimeAndName: true);
        }

        public List<FilterWaveformResultEntity> QueryResults(DateTime startTime, DateTime endTime) {
            return QueryResults(startTime, endTime, orderByTimeAndName: false);
        }

        private List<FilterWaveformResultEntity> QueryResults(DateTime? startTime, DateTime? endTime, bool orderByTimeAndName) {
            using var command = CreateCommand("");
            var sql = $"SELECT {ResultColumns} FROM \"filter_waveform_results\"";
            if (startTime.HasValue && endTime.HasValue) {
                sql += " WHERE \"Time\" >= $start AND \"Time\" <= $end";
                command.Parameters.AddWithValue("$start", FormatDateTime(startTime.Value));
                command.Parameters.AddWithValue("$end", FormatDateTime(endTime.Value));
            }
            if (orderByTimeAndName) {
                sql += " ORDER BY \"Time\", \"Name\"";
            }
            command.CommandText = sql;

            using var reader = command.ExecuteReader();
            var result = new List<FilterWaveformResultEntity>();
            while (reader.Read()) {
                result.Add(ReadResult(reader));
            }
            return result;
        }

        public List<string> GetDistinctNames() {
            using var command = CreateCommand("""
                SELECT DISTINCT "Name" FROM "filter_waveform_results" ORDER BY "Name";
                """);
            using var reader = command.ExecuteReader();
            var result = new List<string>();
            while (reader.Read()) {
                result.Add(reader.GetString(0));
            }
            return result;
        }

        public List<string> GetDistinctSourceCfgPaths() {
            using var command = CreateCommand("""
                SELECT DISTINCT "SourceCfgPath" FROM "filter_waveform_results" WHERE "SourceCfgPath" IS NOT NULL;
                """);
            using var reader = command.ExecuteReader();
            var result = new List<string>();
            while (reader.Read()) {
                result.Add(reader.GetString(0));
            }
            return result;
        }

        public void DeleteResultsBySourceCfgPath(string cfgPath) {
            using var command = CreateCommand("""
                DELETE FROM "filter_waveform_results" WHERE "SourceCfgPath" = $cfgPath;
                """);
            command.Parameters.AddWithValue("$cfgPath", cfgPath);
            command.ExecuteNonQuery();
        }

        private static FilterWaveformResultEntity ReadResult(SqliteDataReader reader) {
            return new FilterWaveformResultEntity {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                Time = ParseDateTime(reader.GetString(2)),
                SwitchType = (SwitchType)reader.GetInt32(3),
                WorkType = (WorkType)reader.GetInt32(4),
                PhaseATimeInterval = reader.GetDouble(5),
                PhaseBTimeInterval = reader.GetDouble(6),
                PhaseCTimeInterval = reader.GetDouble(7),
                PhaseAVoltageZeroCrossingDiff = reader.GetDouble(8),
                PhaseBVoltageZeroCrossingDiff = reader.GetDouble(9),
                PhaseCVoltageZeroCrossingDiff = reader.GetDouble(10),
                PhaseAClosingResistorDurationMs = reader.GetDouble(11),
                PhaseBClosingResistorDurationMs = reader.GetDouble(12),
                PhaseCClosingResistorDurationMs = reader.GetDouble(13),
                PhaseAHasArcReignition = reader.GetInt64(14) != 0,
                PhaseBHasArcReignition = reader.GetInt64(15) != 0,
                PhaseCHasArcReignition = reader.GetInt64(16) != 0,
                ImagePath = reader.IsDBNull(17) ? null : reader.GetString(17),
                SourceCfgPath = reader.IsDBNull(18) ? null : reader.GetString(18)
            };
        }

        private static string FormatDateTime(DateTime value) {
            return value.ToString(DateTimeFormat, CultureInfo.InvariantCulture);
        }

        private static DateTime ParseDateTime(string value) {
            return DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.None);
        }

        public void Dispose() {
            _transaction?.Dispose();
            _transaction = null;
            _connection?.Dispose();
            _connection = null;
        }
    }
}
