using PrsMon.Core.Measurements;

namespace PrsMon.Core.Ocr;

public sealed class LiveScanStateTracker
{
    private readonly int _stableFramesRequired;
    private PressureReading? _lastReading;
    private int _stableFrameCount;

    public LiveScanStateTracker(int stableFramesRequired)
    {
        if (stableFramesRequired < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(stableFramesRequired), "At least one stable frame is required.");
        }

        _stableFramesRequired = stableFramesRequired;
    }

    public int StableFrameCount => _stableFrameCount;

    public bool HasTransientReading => _lastReading is not null;

    public LiveScanObservation ObserveReading(PressureReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        if (reading.Pulse is null)
        {
            ResetStability();
            _lastReading = reading;
            return new LiveScanObservation(LiveScanObservationKind.Partial, reading, _stableFrameCount, IsStable: false);
        }

        if (_lastReading is not null
            && _lastReading.Pulse is not null
            && reading.Systolic == _lastReading.Systolic
            && reading.Diastolic == _lastReading.Diastolic
            && reading.Pulse == _lastReading.Pulse)
        {
            _stableFrameCount++;
        }
        else
        {
            _lastReading = reading;
            _stableFrameCount = 1;
        }

        var isStable = _stableFrameCount >= _stableFramesRequired;
        return new LiveScanObservation(
            isStable ? LiveScanObservationKind.CompleteStable : LiveScanObservationKind.CompleteUnstable,
            reading,
            _stableFrameCount,
            isStable);
    }

    public LiveScanObservation ObserveNoDisplay()
    {
        Clear();
        return new LiveScanObservation(LiveScanObservationKind.NoDisplay, null, _stableFrameCount, IsStable: false);
    }

    public void Clear()
    {
        _lastReading = null;
        ResetStability();
    }

    private void ResetStability()
    {
        _stableFrameCount = 0;
    }
}

public enum LiveScanObservationKind
{
    NoDisplay,
    Partial,
    CompleteUnstable,
    CompleteStable
}

public sealed record LiveScanObservation(
    LiveScanObservationKind Kind,
    PressureReading? Reading,
    int StableFrameCount,
    bool IsStable);
