using System.Globalization;
using Microsoft.Data.Sqlite;
using PrsMon.Core.Measurements;

namespace PrsMon.Mobile.Services;

public sealed class MobileMeasurementStore
{
    private readonly string _databasePath;
    private readonly string _photoDirectory;
    private readonly string _connectionString;
    private bool _initialized;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MobileMeasurementStore()
    {
        var root = Path.Combine(FileSystem.AppDataDirectory, "LocalMeasurements");
        Directory.CreateDirectory(root);
        _databasePath = Path.Combine(root, "prsmon-mobile.db");
        _photoDirectory = Path.Combine(root, "photos");
        Directory.CreateDirectory(_photoDirectory);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = builder.ConnectionString;
    }

    public string DatabasePath => _databasePath;

    public async Task<MobileStoredMeasurement> SavePendingAsync(
        PressureReading reading,
        string sourcePhotoPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePhotoPath);

        await EnsureInitializedAsync(cancellationToken);

        var id = Guid.NewGuid();
        var photoFileName = $"{id:N}{Path.GetExtension(sourcePhotoPath)}";
        if (string.IsNullOrWhiteSpace(Path.GetExtension(photoFileName)))
        {
            photoFileName = $"{id:N}.jpg";
        }

        var photoPath = Path.Combine(_photoDirectory, photoFileName);
        await using (var source = File.OpenRead(sourcePhotoPath))
        await using (var target = File.Create(photoPath))
        {
            await source.CopyToAsync(target, cancellationToken);
        }

        var sha256 = SyncOutboxWriter.ComputeSha256(photoPath);
        var storedReading = reading with { SourcePhotoId = photoFileName };
        var createdAt = DateTimeOffset.UtcNow;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            const string insertSql = @"
                INSERT INTO mobile_readings (
                    id, systolic, diastolic, pulse, measured_at, period, source_photo_id, confidence,
                    photo_path, photo_sha256, sync_status, created_at, last_sync_attempt_at, last_sync_error
                )
                VALUES (
                    $id, $systolic, $diastolic, $pulse, $measured_at, $period, $source_photo_id, $confidence,
                    $photo_path, $photo_sha256, $sync_status, $created_at, NULL, NULL
                );";

            await using var command = new SqliteCommand(insertSql, connection);
            AddReadingParameters(command, id, storedReading);
            command.Parameters.AddWithValue("$photo_path", photoPath);
            command.Parameters.AddWithValue("$photo_sha256", sha256);
            command.Parameters.AddWithValue("$sync_status", (int)MobileSyncStatus.Pending);
            command.Parameters.AddWithValue("$created_at", createdAt.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        return new MobileStoredMeasurement(
            id,
            storedReading,
            photoPath,
            sha256,
            MobileSyncStatus.Pending,
            createdAt,
            LastSyncAttemptAt: null,
            LastSyncError: null);
    }

    public async Task<IReadOnlyList<MobileStoredMeasurement>> ListPendingAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        var items = new List<MobileStoredMeasurement>();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            const string selectSql = @"
                SELECT id, systolic, diastolic, pulse, measured_at, period, source_photo_id, confidence,
                       photo_path, photo_sha256, sync_status, created_at, last_sync_attempt_at, last_sync_error
                FROM mobile_readings
                WHERE sync_status <> $confirmed
                ORDER BY created_at ASC;";

            await using var command = new SqliteCommand(selectSql, connection);
            command.Parameters.AddWithValue("$confirmed", (int)MobileSyncStatus.Confirmed);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(ReadStoredMeasurement(reader));
            }
        }
        finally
        {
            _gate.Release();
        }

        return items;
    }

    public int CountPending()
    {
        EnsureInitialized();

        _gate.Wait();
        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            const string countSql = "SELECT COUNT(*) FROM mobile_readings WHERE sync_status <> $confirmed;";
            using var command = new SqliteCommand(countSql, connection);
            command.Parameters.AddWithValue("$confirmed", (int)MobileSyncStatus.Confirmed);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<MobileStoredMeasurement> ListRecent(int limit = 200)
    {
        EnsureInitialized();

        var items = new List<MobileStoredMeasurement>();
        _gate.Wait();
        try
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();

            const string selectSql = @"
                SELECT id, systolic, diastolic, pulse, measured_at, period, source_photo_id, confidence,
                       photo_path, photo_sha256, sync_status, created_at, last_sync_attempt_at, last_sync_error
                FROM mobile_readings
                ORDER BY measured_at DESC
                LIMIT $limit;";

            using var command = new SqliteCommand(selectSql, connection);
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                items.Add(ReadStoredMeasurement(reader));
            }
        }
        finally
        {
            _gate.Release();
        }

        return items;
    }

    public async Task<MobileSyncStatus?> GetStatusAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            const string selectSql = "SELECT sync_status FROM mobile_readings WHERE id = $id LIMIT 1;";
            await using var command = new SqliteCommand(selectSql, connection);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            var result = await command.ExecuteScalarAsync(cancellationToken);
            return result is null || result == DBNull.Value
                ? null
                : (MobileSyncStatus)Convert.ToInt32(result, CultureInfo.InvariantCulture);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task MarkConfirmedAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await UpdateSyncStatusAsync(id, MobileSyncStatus.Confirmed, null, cancellationToken);
    }

    public async Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken = default)
    {
        await UpdateSyncStatusAsync(id, MobileSyncStatus.Failed, error, cancellationToken);
    }

    private async Task UpdateSyncStatusAsync(
        Guid id,
        MobileSyncStatus status,
        string? error,
        CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            const string updateSql = @"
                UPDATE mobile_readings
                SET sync_status = $sync_status,
                    last_sync_attempt_at = $last_sync_attempt_at,
                    last_sync_error = $last_sync_error
                WHERE id = $id;";

            await using var command = new SqliteCommand(updateSql, connection);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$sync_status", (int)status);
            command.Parameters.AddWithValue("$last_sync_attempt_at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$last_sync_error", (object?)error ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqliteCommand(CreateTableSql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        _gate.Wait();
        try
        {
            if (_initialized)
            {
                return;
            }

            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var command = new SqliteCommand(CreateTableSql, connection);
            command.ExecuteNonQuery();
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void AddReadingParameters(SqliteCommand command, Guid id, PressureReading reading)
    {
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$systolic", reading.Systolic);
        command.Parameters.AddWithValue("$diastolic", reading.Diastolic);
        command.Parameters.AddWithValue("$pulse", (object?)reading.Pulse ?? DBNull.Value);
        command.Parameters.AddWithValue("$measured_at", reading.MeasuredAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$period", (int)reading.Period);
        command.Parameters.AddWithValue("$source_photo_id", (object?)reading.SourcePhotoId ?? DBNull.Value);
        command.Parameters.AddWithValue("$confidence", reading.Confidence);
    }

    private static MobileStoredMeasurement ReadStoredMeasurement(SqliteDataReader reader)
    {
        var id = Guid.Parse(reader.GetString(0));
        var reading = new PressureReading(
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.IsDBNull(3) ? null : reader.GetInt32(3),
            DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
            (MeasurementPeriod)reader.GetInt32(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetDouble(7));

        return new MobileStoredMeasurement(
            id,
            reading,
            reader.GetString(8),
            reader.GetString(9),
            (MobileSyncStatus)reader.GetInt32(10),
            DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture),
            reader.IsDBNull(12) ? null : DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture),
            reader.IsDBNull(13) ? null : reader.GetString(13));
    }

    private const string CreateTableSql = @"
        CREATE TABLE IF NOT EXISTS mobile_readings (
            id TEXT PRIMARY KEY,
            systolic INTEGER NOT NULL,
            diastolic INTEGER NOT NULL,
            pulse INTEGER,
            measured_at TEXT NOT NULL,
            period INTEGER NOT NULL,
            source_photo_id TEXT,
            confidence REAL NOT NULL,
            photo_path TEXT NOT NULL,
            photo_sha256 TEXT NOT NULL,
            sync_status INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            last_sync_attempt_at TEXT,
            last_sync_error TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_mobile_readings_sync_status ON mobile_readings(sync_status, created_at);
        CREATE INDEX IF NOT EXISTS idx_mobile_readings_measured_at ON mobile_readings(measured_at);";
}

public enum MobileSyncStatus
{
    Pending = 0,
    Confirmed = 1,
    Failed = 2
}

public sealed record MobileStoredMeasurement(
    Guid Id,
    PressureReading Reading,
    string PhotoPath,
    string PhotoSha256,
    MobileSyncStatus SyncStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSyncAttemptAt,
    string? LastSyncError);
