namespace PrsMon.Core.Measurements;

public sealed record PressureReading(
    int Systolic,
    int Diastolic,
    int? Pulse,
    DateTimeOffset MeasuredAt,
    MeasurementPeriod Period,
    string? SourcePhotoId,
    double Confidence)
{
    public bool RequiresReview => Confidence < 0.85 || !PressureRangePolicy.IsPlausible(this);
}
