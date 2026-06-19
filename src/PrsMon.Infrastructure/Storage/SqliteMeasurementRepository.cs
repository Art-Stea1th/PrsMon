using System.Globalization;
using Microsoft.Data.Sqlite;
using PrsMon.Core.Measurements;

namespace PrsMon.Infrastructure.Storage;

public sealed class SqliteMeasurementRepository : IMeasurementRepository
{
    private readonly string _connectionString;

    public SqliteMeasurementRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = builder.ConnectionString;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        const string createTableSql = @"
            CREATE TABLE IF NOT EXISTS readings (
                id TEXT PRIMARY KEY,
                systolic INTEGER NOT NULL,
                diastolic INTEGER NOT NULL,
                pulse INTEGER,
                measured_at TEXT NOT NULL UNIQUE,
                period INTEGER NOT NULL,
                source_photo_id TEXT,
                confidence REAL NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_readings_measured_at ON readings(measured_at);
        ";

        using var command = new SqliteCommand(createTableSql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SaveAsync(PressureReading reading, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reading);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        const string insertSql = @"
            INSERT INTO readings (id, systolic, diastolic, pulse, measured_at, period, source_photo_id, confidence, created_at)
            VALUES ($id, $systolic, $diastolic, $pulse, $measured_at, $period, $source_photo_id, $confidence, $created_at)
            ON CONFLICT(measured_at) DO UPDATE SET
                systolic = excluded.systolic,
                diastolic = excluded.diastolic,
                pulse = excluded.pulse,
                period = excluded.period,
                source_photo_id = excluded.source_photo_id,
                confidence = excluded.confidence;
        ";

        using var command = new SqliteCommand(insertSql, connection);
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
        command.Parameters.AddWithValue("$systolic", reading.Systolic);
        command.Parameters.AddWithValue("$diastolic", reading.Diastolic);
        command.Parameters.AddWithValue("$pulse", (object?)reading.Pulse ?? DBNull.Value);
        command.Parameters.AddWithValue("$measured_at", reading.MeasuredAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$period", (int)reading.Period);
        command.Parameters.AddWithValue("$source_photo_id", (object?)reading.SourcePhotoId ?? DBNull.Value);
        command.Parameters.AddWithValue("$confidence", reading.Confidence);
        command.Parameters.AddWithValue("$created_at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PressureReading>> GetRangeAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var results = new List<PressureReading>();

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        const string selectSql = @"
            SELECT systolic, diastolic, pulse, measured_at, period, source_photo_id, confidence
            FROM readings
            WHERE measured_at >= $from AND measured_at <= $to
            ORDER BY measured_at DESC;
        ";

        using var command = new SqliteCommand(selectSql, connection);
        command.Parameters.AddWithValue("$from", from.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$to", to.ToString("O", CultureInfo.InvariantCulture));

        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var systolic = reader.GetInt32(0);
            var diastolic = reader.GetInt32(1);
            var pulse = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2);
            var measuredAtStr = reader.GetString(3);
            var period = (MeasurementPeriod)reader.GetInt32(4);
            var sourcePhotoId = reader.IsDBNull(5) ? null : reader.GetString(5);
            var confidence = reader.GetDouble(6);

            var measuredAt = DateTimeOffset.Parse(measuredAtStr, CultureInfo.InvariantCulture);

            results.Add(new PressureReading(
                systolic,
                diastolic,
                pulse,
                measuredAt,
                period,
                sourcePhotoId,
                confidence));
        }

        return results;
    }
}
