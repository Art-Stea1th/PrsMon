using PrsMon.Core.Measurements;
using Xunit;

namespace PrsMon.Core.Tests.Measurements;

public sealed class PressureRangePolicyTests
{
    [Fact]
    public void IsPlausible_ReturnsTrue_ForNormalReading()
    {
        var reading = new PressureReading(
            125,
            82,
            71,
            DateTimeOffset.Parse("2026-06-14T08:00:00+03:00"),
            MeasurementPeriod.Morning,
            "photo-1",
            0.95);

        Assert.True(PressureRangePolicy.IsPlausible(reading));
    }

    [Fact]
    public void IsPlausible_ReturnsFalse_WhenSystolicIsBelowDiastolic()
    {
        var reading = new PressureReading(
            80,
            120,
            71,
            DateTimeOffset.Parse("2026-06-14T08:00:00+03:00"),
            MeasurementPeriod.Morning,
            "photo-1",
            0.95);

        Assert.False(PressureRangePolicy.IsPlausible(reading));
    }
}
