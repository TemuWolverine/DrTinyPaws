using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using DrTinyPaws.Models;
using DrTinyPaws.Services.Sync;

namespace DrTinyPaws.Services;

public class SqliteDataStore : IDataStore, IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string _databasePath = string.Empty;
    private System.Threading.Timer? _debounceTimer;
    private FileSystemWatcher? _fileWatcher;
    public event EventHandler? DataChanged;
    public string DatabasePath => _databasePath;

    public async Task DeleteDoseGroupAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmdGroup = conn.CreateCommand();
            cmdGroup.CommandText = "UPDATE DoseGroups SET IsDeleted = 1, UpdatedAtUtc = @UpdatedAtUtc WHERE Id = @Id";
            cmdGroup.Parameters.AddWithValue("@Id", id);
            cmdGroup.Parameters.AddWithValue("@UpdatedAtUtc", DateTime.UtcNow.ToString("O"));
            await cmdGroup.ExecuteNonQueryAsync();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public async Task DeleteIntakeAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE MedicationIntakes SET IsDeleted = 1, UpdatedAtUtc = @UpdatedAtUtc WHERE Id = @Id";
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@UpdatedAtUtc", DateTime.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public async Task RestoreIntakeAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE MedicationIntakes SET IsDeleted = 0, UpdatedAtUtc = @UpdatedAtUtc WHERE Id = @Id";
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@UpdatedAtUtc", DateTime.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public async Task UpdateIntakeAsync(string id, int quantity, DateTime takenAt)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE MedicationIntakes SET Quantity = @Quantity, TakenAt = @TakenAt, UpdatedAtUtc = @UpdatedAtUtc WHERE Id = @Id";
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@Quantity", Math.Max(1, quantity));
            cmd.Parameters.AddWithValue("@TakenAt", takenAt.ToString("O"));
            cmd.Parameters.AddWithValue("@UpdatedAtUtc", DateTime.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public async Task DeleteMedicationAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            // Soft delete to maintain history integrity and sync tombstones
            cmd.CommandText = "UPDATE Medications SET IsActive = 0, IsDeleted = 1, UpdatedAtUtc = @UpdatedAtUtc WHERE Id = @Id";
            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@UpdatedAtUtc", DateTime.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public void Dispose()
    {
        _debounceTimer?.Dispose();
        _fileWatcher?.Dispose();
        _lock.Dispose();
    }

    public async Task<DoseGroup?> GetDoseGroupByIdAsync(string id)
    {
        var groups = await GetDoseGroupsAsync();
        return groups.Find(g => g.Id == id);
    }

    public async Task<List<DoseGroup>> GetDoseGroupsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Description, ColorHex, CreatedAt FROM DoseGroups WHERE IsDeleted = 0 ORDER BY Name ASC";

            using var reader = await cmd.ExecuteReaderAsync();
            var groups = new List<DoseGroup>();
            while (await reader.ReadAsync())
            {
                groups.Add(new DoseGroup
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    Description = reader.IsDBNull(2) ? null : reader.GetString(2),
                    ColorHex = reader.IsDBNull(3) ? null : reader.GetString(3),
                    CreatedAt = DateTime.Parse(reader.GetString(4))
                });
            }

            foreach (var g in groups)
            {
                using var itemCmd = conn.CreateCommand();
                itemCmd.CommandText = @"
                    SELECT i.Id, i.DoseGroupId, i.MedicationId, i.Quantity,
                           m.Name, m.ColorHex, m.Dosage
                    FROM DoseGroupItems i
                    LEFT JOIN Medications m ON i.MedicationId = m.Id
                    WHERE i.DoseGroupId = @GroupId;
                ";
                itemCmd.Parameters.AddWithValue("@GroupId", g.Id);
                using var itemReader = await itemCmd.ExecuteReaderAsync();
                while (await itemReader.ReadAsync())
                {
                    g.Items.Add(new DoseGroupItem
                    {
                        Id = itemReader.GetString(0),
                        DoseGroupId = itemReader.GetString(1),
                        MedicationId = itemReader.GetString(2),
                        Quantity = itemReader.GetInt32(3),
                        MedicationName = itemReader.IsDBNull(4) ? "Unknown" : itemReader.GetString(4),
                        MedicationColorHex = itemReader.IsDBNull(5) ? string.Empty : itemReader.GetString(5),
                        MedicationDosage = itemReader.IsDBNull(6) ? null : itemReader.GetString(6)
                    });
                }
            }

            return groups;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<List<MedicationIntake>> GetIntakesForDateRangeAsync(DateTime startDate, DateTime endDate)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT i.Id, i.MedicationId, i.Quantity, i.TakenAt, i.Notes,
                       m.Name, m.ColorHex, m.Dosage
                FROM MedicationIntakes i
                LEFT JOIN Medications m ON i.MedicationId = m.Id
                WHERE i.IsDeleted = 0 AND i.TakenAt >= @StartDate AND i.TakenAt <= @EndDate
                ORDER BY i.TakenAt DESC;
            ";
            cmd.Parameters.AddWithValue("@StartDate", startDate.ToString("O"));
            cmd.Parameters.AddWithValue("@EndDate", endDate.ToString("O"));

            using var reader = await cmd.ExecuteReaderAsync();
            var list = new List<MedicationIntake>();
            while (await reader.ReadAsync())
            {
                list.Add(new MedicationIntake
                {
                    Id = reader.GetString(0),
                    MedicationId = reader.GetString(1),
                    Quantity = reader.GetInt32(2),
                    TakenAt = DateTime.Parse(reader.GetString(3)),
                    Notes = reader.IsDBNull(4) ? null : reader.GetString(4),
                    MedicationName = reader.IsDBNull(5) ? "Unknown" : reader.GetString(5),
                    MedicationColorHex = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    MedicationDosage = reader.IsDBNull(7) ? null : reader.GetString(7)
                });
            }
            return list;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<List<Medication>> GetLastAddedMedicationsAsync(int count = 4)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Dosage, ColorHex, Schedule, ReminderTime, Notes, IsActive, CreatedAt FROM Medications WHERE IsActive = 1 AND IsDeleted = 0 ORDER BY CreatedAt DESC, rowid DESC LIMIT @Limit";
            cmd.Parameters.AddWithValue("@Limit", count);

            using var reader = await cmd.ExecuteReaderAsync();
            var list = new List<Medication>();
            while (await reader.ReadAsync())
            {
                list.Add(new Medication
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    Dosage = reader.IsDBNull(2) ? null : reader.GetString(2),
                    ColorHex = reader.GetString(3),
                    Schedule = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ReminderTime = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
                    IsActive = reader.GetInt32(7) == 1,
                    CreatedAt = DateTime.Parse(reader.GetString(8))
                });
            }
            return list;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<Medication?> GetMedicationByIdAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, Dosage, ColorHex, Schedule, ReminderTime, Notes, IsActive, CreatedAt FROM Medications WHERE Id = @Id AND IsDeleted = 0";
            cmd.Parameters.AddWithValue("@Id", id);

            using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                return new Medication
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    Dosage = reader.IsDBNull(2) ? null : reader.GetString(2),
                    ColorHex = reader.GetString(3),
                    Schedule = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ReminderTime = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
                    IsActive = reader.GetInt32(7) == 1,
                    CreatedAt = DateTime.Parse(reader.GetString(8))
                };
            }
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<List<Medication>> GetMedicationsAsync(bool includeInactive = false)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = includeInactive
                ? "SELECT Id, Name, Dosage, ColorHex, Schedule, ReminderTime, Notes, IsActive, CreatedAt FROM Medications WHERE IsDeleted = 0 ORDER BY Name ASC"
                : "SELECT Id, Name, Dosage, ColorHex, Schedule, ReminderTime, Notes, IsActive, CreatedAt FROM Medications WHERE IsActive = 1 AND IsDeleted = 0 ORDER BY Name ASC";

            using var reader = await cmd.ExecuteReaderAsync();
            var list = new List<Medication>();
            while (await reader.ReadAsync())
            {
                list.Add(new Medication
                {
                    Id = reader.GetString(0),
                    Name = reader.GetString(1),
                    Dosage = reader.IsDBNull(2) ? null : reader.GetString(2),
                    ColorHex = reader.GetString(3),
                    Schedule = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ReminderTime = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
                    IsActive = reader.GetInt32(7) == 1,
                    CreatedAt = DateTime.Parse(reader.GetString(8))
                });
            }
            return list;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<List<MedicationIntake>> GetRecentIntakesAsync(int limit = 200)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT i.Id, i.MedicationId, i.Quantity, i.TakenAt, i.Notes,
                       m.Name, m.ColorHex, m.Dosage
                FROM MedicationIntakes i
                LEFT JOIN Medications m ON i.MedicationId = m.Id
                WHERE i.IsDeleted = 0
                ORDER BY i.TakenAt DESC
                LIMIT @Limit;
            ";
            cmd.Parameters.AddWithValue("@Limit", limit);

            using var reader = await cmd.ExecuteReaderAsync();
            var list = new List<MedicationIntake>();
            while (await reader.ReadAsync())
            {
                list.Add(new MedicationIntake
                {
                    Id = reader.GetString(0),
                    MedicationId = reader.GetString(1),
                    Quantity = reader.GetInt32(2),
                    TakenAt = DateTime.Parse(reader.GetString(3)),
                    Notes = reader.IsDBNull(4) ? null : reader.GetString(4),
                    MedicationName = reader.IsDBNull(5) ? "Unknown" : reader.GetString(5),
                    MedicationColorHex = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    MedicationDosage = reader.IsDBNull(7) ? null : reader.GetString(7)
                });
            }
            return list;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<PillLoggerImportResult> ImportPillLoggerDatabaseAsync(string sourceDbPath, bool clearExistingData = true)
    {
        await _lock.WaitAsync();
        try
        {
            var importer = new PillLoggerImporter();
            var result = await importer.ImportAsync(sourceDbPath, _databasePath, clearExistingData);
            if (result.Success)
            {
                NotifyDataChanged();
            }
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(_databasePath))
        {
            _databasePath = LoadDatabasePath();
        }
        var dbDir = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrEmpty(dbDir) && !Directory.Exists(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }

        await ExecuteNonQueryAsync(@"
            CREATE TABLE IF NOT EXISTS Medications (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                Dosage TEXT,
                ColorHex TEXT NOT NULL,
                Schedule TEXT,
                ReminderTime TEXT,
                Notes TEXT,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS MedicationIntakes (
                Id TEXT PRIMARY KEY,
                MedicationId TEXT NOT NULL,
                Quantity INTEGER NOT NULL,
                TakenAt TEXT NOT NULL,
                Notes TEXT
            );

            CREATE TABLE IF NOT EXISTS DoseGroups (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                Description TEXT,
                ColorHex TEXT,
                CreatedAt TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS DoseGroupItems (
                Id TEXT PRIMARY KEY,
                DoseGroupId TEXT NOT NULL,
                MedicationId TEXT NOT NULL,
                Quantity INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_intakes_takenat ON MedicationIntakes(TakenAt);
            CREATE INDEX IF NOT EXISTS idx_groupitems_groupid ON DoseGroupItems(DoseGroupId);
        ");

        await EnsureSyncColumnsAsync();
        SetupFileWatcher();
    }

    public async Task LogIntakeAsync(MedicationIntake intake)
    {
        await LogIntakesAsync([intake]);
    }

    public async Task LogIntakesAsync(IEnumerable<MedicationIntake> intakes)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var tx = conn.BeginTransaction();
            foreach (var intake in intakes)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                var nowUtc = DateTime.UtcNow;
                intake.UpdatedAtUtc = nowUtc;
                intake.IsDeleted = false;
                cmd.CommandText = @"
                    INSERT INTO MedicationIntakes (Id, MedicationId, Quantity, TakenAt, Notes, UpdatedAtUtc, IsDeleted)
                    VALUES (@Id, @MedicationId, @Quantity, @TakenAt, @Notes, @UpdatedAtUtc, 0);
                ";
                cmd.Parameters.AddWithValue("@Id", string.IsNullOrEmpty(intake.Id) ? Guid.NewGuid().ToString() : intake.Id);
                cmd.Parameters.AddWithValue("@MedicationId", intake.MedicationId);
                cmd.Parameters.AddWithValue("@Quantity", intake.Quantity);
                cmd.Parameters.AddWithValue("@TakenAt", intake.TakenAt.ToString("O"));
                cmd.Parameters.AddWithValue("@Notes", (object?)intake.Notes ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@UpdatedAtUtc", nowUtc.ToString("O"));

                await cmd.ExecuteNonQueryAsync();
            }
            tx.Commit();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public async Task SaveDoseGroupAsync(DoseGroup group)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var tx = conn.BeginTransaction();

            var nowUtc = DateTime.UtcNow;
            group.UpdatedAtUtc = nowUtc;
            group.IsDeleted = false;

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO DoseGroups (Id, Name, Description, ColorHex, CreatedAt, UpdatedAtUtc, IsDeleted)
                VALUES (@Id, @Name, @Description, @ColorHex, @CreatedAt, @UpdatedAtUtc, 0)
                ON CONFLICT(Id) DO UPDATE SET
                    Name = excluded.Name,
                    Description = excluded.Description,
                    ColorHex = excluded.ColorHex,
                    UpdatedAtUtc = excluded.UpdatedAtUtc,
                    IsDeleted = 0;
            ";
            cmd.Parameters.AddWithValue("@Id", group.Id);
            cmd.Parameters.AddWithValue("@Name", group.Name);
            cmd.Parameters.AddWithValue("@Description", (object?)group.Description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ColorHex", (object?)group.ColorHex ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@CreatedAt", group.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("@UpdatedAtUtc", nowUtc.ToString("O"));
            await cmd.ExecuteNonQueryAsync();

            // Replace items
            using var deleteCmd = conn.CreateCommand();
            deleteCmd.Transaction = tx;
            deleteCmd.CommandText = "DELETE FROM DoseGroupItems WHERE DoseGroupId = @GroupId";
            deleteCmd.Parameters.AddWithValue("@GroupId", group.Id);
            await deleteCmd.ExecuteNonQueryAsync();

            foreach (var item in group.Items)
            {
                using var insertItemCmd = conn.CreateCommand();
                insertItemCmd.Transaction = tx;
                insertItemCmd.CommandText = @"
                    INSERT INTO DoseGroupItems (Id, DoseGroupId, MedicationId, Quantity)
                    VALUES (@Id, @DoseGroupId, @MedicationId, @Quantity);
                ";
                insertItemCmd.Parameters.AddWithValue("@Id", string.IsNullOrEmpty(item.Id) ? Guid.NewGuid().ToString() : item.Id);
                insertItemCmd.Parameters.AddWithValue("@DoseGroupId", group.Id);
                insertItemCmd.Parameters.AddWithValue("@MedicationId", item.MedicationId);
                insertItemCmd.Parameters.AddWithValue("@Quantity", item.Quantity);
                await insertItemCmd.ExecuteNonQueryAsync();
            }

            tx.Commit();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public async Task SaveMedicationAsync(Medication medication)
    {
        await _lock.WaitAsync();
        try
        {
            var nowUtc = DateTime.UtcNow;
            medication.UpdatedAtUtc = nowUtc;
            medication.IsDeleted = false;

            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO Medications (Id, Name, Dosage, ColorHex, Schedule, ReminderTime, Notes, IsActive, CreatedAt, UpdatedAtUtc, IsDeleted)
                VALUES (@Id, @Name, @Dosage, @ColorHex, @Schedule, @ReminderTime, @Notes, @IsActive, @CreatedAt, @UpdatedAtUtc, 0)
                ON CONFLICT(Id) DO UPDATE SET
                    Name = excluded.Name,
                    Dosage = excluded.Dosage,
                    ColorHex = excluded.ColorHex,
                    Schedule = excluded.Schedule,
                    ReminderTime = excluded.ReminderTime,
                    Notes = excluded.Notes,
                    IsActive = excluded.IsActive,
                    UpdatedAtUtc = excluded.UpdatedAtUtc,
                    IsDeleted = 0;
            ";

            cmd.Parameters.AddWithValue("@Id", medication.Id);
            cmd.Parameters.AddWithValue("@Name", medication.Name);
            cmd.Parameters.AddWithValue("@Dosage", (object?)medication.Dosage ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ColorHex", medication.ColorHex);
            cmd.Parameters.AddWithValue("@Schedule", (object?)medication.Schedule ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ReminderTime", (object?)medication.ReminderTime ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Notes", (object?)medication.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@IsActive", medication.IsActive ? 1 : 0);
            cmd.Parameters.AddWithValue("@CreatedAt", medication.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("@UpdatedAtUtc", nowUtc.ToString("O"));

            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _lock.Release();
        }
        NotifyDataChanged();
    }

    public async Task SetDatabasePathAsync(string newPath)
    {
        if (string.IsNullOrWhiteSpace(newPath) || newPath == _databasePath)
            return;

        var newDir = Path.GetDirectoryName(newPath);
        if (!string.IsNullOrEmpty(newDir) && !Directory.Exists(newDir))
        {
            Directory.CreateDirectory(newDir);
        }

        _databasePath = newPath;
        var configPath = GetConfigFilePath();
        var escapedPath = _databasePath.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var json = $"{{\n  \"DatabasePath\": \"{escapedPath}\"\n}}";
        await File.WriteAllTextAsync(configPath, json);

        SetupFileWatcher();
        await InitializeAsync();
        NotifyDataChanged();
    }

    private SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection($"Data Source={_databasePath}");
        conn.Open();
        return conn;
    }

    private async Task ExecuteNonQueryAsync(string sql)
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    private string GetConfigFilePath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(appData, "DrTinyPaws");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        return Path.Combine(dir, "config.json");
    }

    private string LoadDatabasePath()
    {
        try
        {
            var configPath = GetConfigFilePath();
            if (File.Exists(configPath))
            {
                var json = File.ReadAllText(configPath);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("DatabasePath", out var pathProp))
                {
                    var customPath = pathProp.GetString();
                    if (!string.IsNullOrWhiteSpace(customPath))
                    {
                        return customPath;
                    }
                }
            }
        }
        catch
        {
            // Ignore config read errors and fall back to default
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(appData, "DrTinyPaws", "drtinypaws.db");
    }

    private void NotifyDataChanged()
    {
        DataChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDatabaseFileChanged()
    {
        // Debounce to avoid multiple rapid triggers while syncing
        _debounceTimer?.Dispose();
        _debounceTimer = new System.Threading.Timer(_ =>
        {
            NotifyDataChanged();
        }, null, 500, Timeout.Infinite);
    }

    private void SetupFileWatcher()
    {
        _fileWatcher?.Dispose();
        _fileWatcher = null;

        try
        {
            var dir = Path.GetDirectoryName(_databasePath);
            var fileName = Path.GetFileName(_databasePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                _fileWatcher = new FileSystemWatcher(dir, fileName)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };

                _fileWatcher.Changed += (s, e) => OnDatabaseFileChanged();
                _fileWatcher.Created += (s, e) => OnDatabaseFileChanged();
            }
        }
        catch
        {
            // Best effort file watcher
        }
    }

    public async Task<SyncSnapshot> ExportSyncSnapshotAsync()
    {
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            var snapshot = new SyncSnapshot
            {
                ExportedAtUtc = DateTime.UtcNow
            };

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, Name, Dosage, ColorHex, Schedule, ReminderTime, Notes, IsActive, CreatedAt, UpdatedAtUtc, IsDeleted FROM Medications";
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    snapshot.Medications.Add(new Medication
                    {
                        Id = reader.GetString(0),
                        Name = reader.GetString(1),
                        Dosage = reader.IsDBNull(2) ? null : reader.GetString(2),
                        ColorHex = reader.GetString(3),
                        Schedule = reader.IsDBNull(4) ? null : reader.GetString(4),
                        ReminderTime = reader.IsDBNull(5) ? null : reader.GetString(5),
                        Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
                        IsActive = reader.GetInt32(7) == 1,
                        CreatedAt = DateTime.Parse(reader.GetString(8)),
                        UpdatedAtUtc = DateTime.Parse(reader.GetString(9), null, System.Globalization.DateTimeStyles.RoundtripKind),
                        IsDeleted = reader.GetInt32(10) == 1
                    });
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, MedicationId, Quantity, TakenAt, Notes, UpdatedAtUtc, IsDeleted FROM MedicationIntakes";
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    snapshot.Intakes.Add(new MedicationIntake
                    {
                        Id = reader.GetString(0),
                        MedicationId = reader.GetString(1),
                        Quantity = reader.GetInt32(2),
                        TakenAt = DateTime.Parse(reader.GetString(3)),
                        Notes = reader.IsDBNull(4) ? null : reader.GetString(4),
                        UpdatedAtUtc = DateTime.Parse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
                        IsDeleted = reader.GetInt32(6) == 1
                    });
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT Id, Name, Description, ColorHex, CreatedAt, UpdatedAtUtc, IsDeleted FROM DoseGroups";
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    snapshot.DoseGroups.Add(new DoseGroup
                    {
                        Id = reader.GetString(0),
                        Name = reader.GetString(1),
                        Description = reader.IsDBNull(2) ? null : reader.GetString(2),
                        ColorHex = reader.IsDBNull(3) ? null : reader.GetString(3),
                        CreatedAt = DateTime.Parse(reader.GetString(4)),
                        UpdatedAtUtc = DateTime.Parse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind),
                        IsDeleted = reader.GetInt32(6) == 1
                    });
                }
            }

            foreach (var group in snapshot.DoseGroups)
            {
                using var itemCmd = conn.CreateCommand();
                itemCmd.CommandText = "SELECT Id, DoseGroupId, MedicationId, Quantity FROM DoseGroupItems WHERE DoseGroupId = @GroupId";
                itemCmd.Parameters.AddWithValue("@GroupId", group.Id);
                using var itemReader = await itemCmd.ExecuteReaderAsync();
                while (await itemReader.ReadAsync())
                {
                    group.Items.Add(new DoseGroupItem
                    {
                        Id = itemReader.GetString(0),
                        DoseGroupId = itemReader.GetString(1),
                        MedicationId = itemReader.GetString(2),
                        Quantity = itemReader.GetInt32(3)
                    });
                }
            }

            return snapshot;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> MergeSyncSnapshotAsync(SyncSnapshot remote)
    {
        var anyChanged = false;
        await _lock.WaitAsync();
        try
        {
            using var conn = CreateConnection();
            using var tx = conn.BeginTransaction();

            foreach (var med in remote.Medications)
            {
                var localUpdated = await GetUpdatedAtUtcAsync(conn, tx, "Medications", med.Id);
                if (localUpdated == null || med.UpdatedAtUtc.ToUniversalTime() > localUpdated.Value)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT INTO Medications (Id, Name, Dosage, ColorHex, Schedule, ReminderTime, Notes, IsActive, CreatedAt, UpdatedAtUtc, IsDeleted)
                        VALUES (@Id, @Name, @Dosage, @ColorHex, @Schedule, @ReminderTime, @Notes, @IsActive, @CreatedAt, @UpdatedAtUtc, @IsDeleted)
                        ON CONFLICT(Id) DO UPDATE SET
                            Name = excluded.Name,
                            Dosage = excluded.Dosage,
                            ColorHex = excluded.ColorHex,
                            Schedule = excluded.Schedule,
                            ReminderTime = excluded.ReminderTime,
                            Notes = excluded.Notes,
                            IsActive = excluded.IsActive,
                            UpdatedAtUtc = excluded.UpdatedAtUtc,
                            IsDeleted = excluded.IsDeleted;
                    ";
                    cmd.Parameters.AddWithValue("@Id", med.Id);
                    cmd.Parameters.AddWithValue("@Name", med.Name);
                    cmd.Parameters.AddWithValue("@Dosage", (object?)med.Dosage ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ColorHex", med.ColorHex);
                    cmd.Parameters.AddWithValue("@Schedule", (object?)med.Schedule ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ReminderTime", (object?)med.ReminderTime ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Notes", (object?)med.Notes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@IsActive", med.IsActive ? 1 : 0);
                    cmd.Parameters.AddWithValue("@CreatedAt", med.CreatedAt.ToString("O"));
                    cmd.Parameters.AddWithValue("@UpdatedAtUtc", med.UpdatedAtUtc.ToUniversalTime().ToString("O"));
                    cmd.Parameters.AddWithValue("@IsDeleted", med.IsDeleted ? 1 : 0);
                    await cmd.ExecuteNonQueryAsync();
                    anyChanged = true;
                }
            }

            foreach (var intake in remote.Intakes)
            {
                var localUpdated = await GetUpdatedAtUtcAsync(conn, tx, "MedicationIntakes", intake.Id);
                if (localUpdated == null || intake.UpdatedAtUtc.ToUniversalTime() > localUpdated.Value)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT INTO MedicationIntakes (Id, MedicationId, Quantity, TakenAt, Notes, UpdatedAtUtc, IsDeleted)
                        VALUES (@Id, @MedicationId, @Quantity, @TakenAt, @Notes, @UpdatedAtUtc, @IsDeleted)
                        ON CONFLICT(Id) DO UPDATE SET
                            MedicationId = excluded.MedicationId,
                            Quantity = excluded.Quantity,
                            TakenAt = excluded.TakenAt,
                            Notes = excluded.Notes,
                            UpdatedAtUtc = excluded.UpdatedAtUtc,
                            IsDeleted = excluded.IsDeleted;
                    ";
                    cmd.Parameters.AddWithValue("@Id", intake.Id);
                    cmd.Parameters.AddWithValue("@MedicationId", intake.MedicationId);
                    cmd.Parameters.AddWithValue("@Quantity", intake.Quantity);
                    cmd.Parameters.AddWithValue("@TakenAt", intake.TakenAt.ToString("O"));
                    cmd.Parameters.AddWithValue("@Notes", (object?)intake.Notes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@UpdatedAtUtc", intake.UpdatedAtUtc.ToUniversalTime().ToString("O"));
                    cmd.Parameters.AddWithValue("@IsDeleted", intake.IsDeleted ? 1 : 0);
                    await cmd.ExecuteNonQueryAsync();
                    anyChanged = true;
                }
            }

            foreach (var group in remote.DoseGroups)
            {
                var localUpdated = await GetUpdatedAtUtcAsync(conn, tx, "DoseGroups", group.Id);
                if (localUpdated == null || group.UpdatedAtUtc.ToUniversalTime() > localUpdated.Value)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT INTO DoseGroups (Id, Name, Description, ColorHex, CreatedAt, UpdatedAtUtc, IsDeleted)
                        VALUES (@Id, @Name, @Description, @ColorHex, @CreatedAt, @UpdatedAtUtc, @IsDeleted)
                        ON CONFLICT(Id) DO UPDATE SET
                            Name = excluded.Name,
                            Description = excluded.Description,
                            ColorHex = excluded.ColorHex,
                            UpdatedAtUtc = excluded.UpdatedAtUtc,
                            IsDeleted = excluded.IsDeleted;
                    ";
                    cmd.Parameters.AddWithValue("@Id", group.Id);
                    cmd.Parameters.AddWithValue("@Name", group.Name);
                    cmd.Parameters.AddWithValue("@Description", (object?)group.Description ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ColorHex", (object?)group.ColorHex ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@CreatedAt", group.CreatedAt.ToString("O"));
                    cmd.Parameters.AddWithValue("@UpdatedAtUtc", group.UpdatedAtUtc.ToUniversalTime().ToString("O"));
                    cmd.Parameters.AddWithValue("@IsDeleted", group.IsDeleted ? 1 : 0);
                    await cmd.ExecuteNonQueryAsync();

                    using var delItems = conn.CreateCommand();
                    delItems.Transaction = tx;
                    delItems.CommandText = "DELETE FROM DoseGroupItems WHERE DoseGroupId = @GroupId";
                    delItems.Parameters.AddWithValue("@GroupId", group.Id);
                    await delItems.ExecuteNonQueryAsync();

                    foreach (var item in group.Items)
                    {
                        using var insItem = conn.CreateCommand();
                        insItem.Transaction = tx;
                        insItem.CommandText = "INSERT INTO DoseGroupItems (Id, DoseGroupId, MedicationId, Quantity) VALUES (@Id, @DoseGroupId, @MedicationId, @Quantity)";
                        insItem.Parameters.AddWithValue("@Id", string.IsNullOrEmpty(item.Id) ? Guid.NewGuid().ToString() : item.Id);
                        insItem.Parameters.AddWithValue("@DoseGroupId", group.Id);
                        insItem.Parameters.AddWithValue("@MedicationId", item.MedicationId);
                        insItem.Parameters.AddWithValue("@Quantity", item.Quantity);
                        await insItem.ExecuteNonQueryAsync();
                    }
                    anyChanged = true;
                }
            }

            tx.Commit();
        }
        finally
        {
            _lock.Release();
        }

        if (anyChanged)
        {
            NotifyDataChanged();
        }

        return anyChanged;
    }

    private static async Task<DateTime?> GetUpdatedAtUtcAsync(SqliteConnection conn, SqliteTransaction tx, string table, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT UpdatedAtUtc FROM {table} WHERE Id = @Id LIMIT 1";
        cmd.Parameters.AddWithValue("@Id", id);
        var result = await cmd.ExecuteScalarAsync();
        if (result is string s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
        {
            return dt.ToUniversalTime();
        }
        return null;
    }

    private async Task EnsureSyncColumnsAsync()
    {
        var defaultTime = DateTime.UtcNow.ToString("O");
        foreach (var table in new[] { "Medications", "MedicationIntakes", "DoseGroups" })
        {
            await EnsureColumnAsync(table, "UpdatedAtUtc", $"TEXT NOT NULL DEFAULT '{defaultTime}'");
            await EnsureColumnAsync(table, "IsDeleted", "INTEGER NOT NULL DEFAULT 0");
        }
    }

    private async Task EnsureColumnAsync(string table, string column, string definition)
    {
        using var conn = CreateConnection();
        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = await checkCmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using var alterCmd = conn.CreateCommand();
        alterCmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        await alterCmd.ExecuteNonQueryAsync();
    }
}