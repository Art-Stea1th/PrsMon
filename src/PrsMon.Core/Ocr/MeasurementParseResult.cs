using PrsMon.Core.Measurements;

namespace PrsMon.Core.Ocr;

public sealed record MeasurementParseResult(
    PressureReading? Reading,
    IReadOnlyList<string> Warnings)
{
    public bool IsSuccess => Reading is not null && Warnings.Count == 0;
}
