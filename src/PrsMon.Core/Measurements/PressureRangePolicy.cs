namespace PrsMon.Core.Measurements;

public static class PressureRangePolicy
{
    public static bool IsPlausible(PressureReading reading)
    {
        return reading.Systolic is >= 60 and <= 260
            && reading.Diastolic is >= 35 and <= 160
            && reading.Systolic > reading.Diastolic
            && reading.Pulse is null or (>= 35 and <= 220);
    }
}
