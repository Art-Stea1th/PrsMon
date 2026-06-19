using System;
using PrsMon.Core.Measurements;
using PrsMon.Core.Ocr;
using Xunit;

namespace PrsMon.Core.Tests.Ocr;

public sealed class LiveScanStateTrackerTests
{
    [Fact]
    public void ObserveReading_WithMissingPulse_IsPartialAndNeverStable()
    {
        var tracker = new LiveScanStateTracker(stableFramesRequired: 2);
        var reading = NewReading(148, 97, pulse: null);

        var first = tracker.ObserveReading(reading);
        var second = tracker.ObserveReading(reading);

        Assert.Equal(LiveScanObservationKind.Partial, first.Kind);
        Assert.Equal(LiveScanObservationKind.Partial, second.Kind);
        Assert.False(first.IsStable);
        Assert.False(second.IsStable);
        Assert.Equal(0, tracker.StableFrameCount);
        Assert.True(tracker.HasTransientReading);
    }

    [Fact]
    public void ObserveReading_RequiresStableFullTripleIncludingPulse()
    {
        var tracker = new LiveScanStateTracker(stableFramesRequired: 2);

        var first = tracker.ObserveReading(NewReading(148, 97, 94));
        var changedPulse = tracker.ObserveReading(NewReading(148, 97, 88));
        var stable = tracker.ObserveReading(NewReading(148, 97, 88));

        Assert.Equal(LiveScanObservationKind.CompleteUnstable, first.Kind);
        Assert.Equal(1, first.StableFrameCount);
        Assert.Equal(LiveScanObservationKind.CompleteUnstable, changedPulse.Kind);
        Assert.Equal(1, changedPulse.StableFrameCount);
        Assert.Equal(LiveScanObservationKind.CompleteStable, stable.Kind);
        Assert.True(stable.IsStable);
        Assert.Equal(2, stable.StableFrameCount);
    }

    [Fact]
    public void ObserveNoDisplay_ClearsTransientValuesAndStability()
    {
        var tracker = new LiveScanStateTracker(stableFramesRequired: 2);
        tracker.ObserveReading(NewReading(133, 93, 88));

        var noDisplay = tracker.ObserveNoDisplay();

        Assert.Equal(LiveScanObservationKind.NoDisplay, noDisplay.Kind);
        Assert.False(noDisplay.IsStable);
        Assert.False(tracker.HasTransientReading);
        Assert.Equal(0, tracker.StableFrameCount);
    }

    private static PressureReading NewReading(int sys, int dia, int? pulse) =>
        new(
            sys,
            dia,
            pulse,
            DateTimeOffset.Parse("2026-06-18T21:55:00+03:00"),
            MeasurementPeriod.Evening,
            SourcePhotoId: null,
            Confidence: 0.9);
}
