using PrsMon.Core.Measurements;

namespace PrsMon.Infrastructure.Storage;

public interface IMeasurementRepository
{
    Task SaveAsync(PressureReading reading, CancellationToken cancellationToken);

    Task<IReadOnlyList<PressureReading>> GetRangeAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);
}
