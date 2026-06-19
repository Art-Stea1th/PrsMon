using System;
using PrsMon.Core.Measurements;
using PrsMon.Core.Ocr;
using Xunit;

namespace PrsMon.Core.Tests.Ocr;

public sealed class PressureOcrParserTests
{
    private readonly PressureOcrParser _parser = new();

    [Fact]
    public void Parse_WithValidThreeNumbers_ReturnsPlausibleReading()
    {
        // Arrange
        var blocks = new[]
        {
            new OcrTextBlock("SYS 120", 0.95, 0, 0, 100, 30),
            new OcrTextBlock("DIA 80", 0.92, 0, 40, 100, 30),
            new OcrTextBlock("PULSE 68", 0.89, 0, 80, 100, 30)
        };
        var ocr = new OcrResult(
            "photo-123.jpg",
            blocks,
            DateTimeOffset.Parse("2026-06-14T08:00:00+03:00")
        );
        var timestamp = DateTimeOffset.Parse("2026-06-14T08:00:00+03:00");

        // Act
        var result = _parser.Parse(ocr, timestamp, MeasurementPeriod.Morning);

        // Assert
        Assert.NotNull(result.Reading);
        Assert.Empty(result.Warnings);
        Assert.Equal(120, result.Reading.Systolic);
        Assert.Equal(80, result.Reading.Diastolic);
        Assert.Equal(68, result.Reading.Pulse);
        Assert.Equal(MeasurementPeriod.Morning, result.Reading.Period);
        Assert.Equal("photo-123.jpg", result.Reading.SourcePhotoId);
        Assert.Equal(0.92, result.Reading.Confidence); // Blocks average: (0.95 + 0.92 + 0.89) / 3 = 0.92
    }

    [Fact]
    public void Parse_WithTwoNumbers_ReturnsReadingWithoutPulse()
    {
        // Arrange
        var blocks = new[]
        {
            new OcrTextBlock("135", 0.91, 0, 0, 100, 30),
            new OcrTextBlock("85", 0.89, 0, 40, 100, 30)
        };
        var ocr = new OcrResult(
            "photo-456.jpg",
            blocks,
            DateTimeOffset.Parse("2026-06-14T21:00:00+03:00")
        );
        var timestamp = DateTimeOffset.Parse("2026-06-14T21:00:00+03:00");

        // Act
        var result = _parser.Parse(ocr, timestamp, MeasurementPeriod.Evening);

        // Assert
        Assert.NotNull(result.Reading);
        Assert.Empty(result.Warnings);
        Assert.Equal(135, result.Reading.Systolic);
        Assert.Equal(85, result.Reading.Diastolic);
        Assert.Null(result.Reading.Pulse);
        Assert.Equal(MeasurementPeriod.Evening, result.Reading.Period);
    }

    [Fact]
    public void Parse_WithLessThanTwoNumbers_ReturnsNullReadingAndWarning()
    {
        // Arrange
        var blocks = new[]
        {
            new OcrTextBlock("ONLY ONE NUMBER 120 HERE", 0.85, 0, 0, 100, 30)
        };
        var ocr = new OcrResult(
            "photo-789.jpg",
            blocks,
            DateTimeOffset.UtcNow
        );
        var timestamp = DateTimeOffset.Now;

        // Act
        var result = _parser.Parse(ocr, timestamp, MeasurementPeriod.Morning);

        // Assert
        Assert.Null(result.Reading);
        Assert.Single(result.Warnings);
        Assert.Contains("systolic and diastolic", result.Warnings[0]);
    }

    [Fact]
    public void Parse_WithSlashPattern_ReturnsReading()
    {
        var ocr = new OcrResult(
            "live.jpg",
            [new OcrTextBlock("120/80/68", 0.95, 0, 0, 200, 40)],
            DateTimeOffset.UtcNow);

        var result = _parser.Parse(ocr, DateTimeOffset.Now, MeasurementPeriod.Morning);

        Assert.NotNull(result.Reading);
        Assert.Equal(120, result.Reading.Systolic);
        Assert.Equal(80, result.Reading.Diastolic);
        Assert.Equal(68, result.Reading.Pulse);
    }

    [Fact]
    public void Parse_WithSpatialBlocks_ReturnsReadingByPosition()
    {
        var blocks = new[]
        {
            new OcrTextBlock("118", 0.91, 10, 20, 80, 30),
            new OcrTextBlock("76", 0.90, 10, 70, 80, 30),
            new OcrTextBlock("72", 0.88, 10, 120, 80, 30)
        };
        var ocr = new OcrResult("photo-spatial.jpg", blocks, DateTimeOffset.UtcNow);

        var result = _parser.Parse(ocr, DateTimeOffset.Now, MeasurementPeriod.Evening);

        Assert.NotNull(result.Reading);
        Assert.Equal(118, result.Reading.Systolic);
        Assert.Equal(76, result.Reading.Diastolic);
        Assert.Equal(72, result.Reading.Pulse);
    }

    [Fact]
    public void Parse_WithMonitorRows_DoesNotShiftDiaAndPulseIntoSys()
    {
        var blocks = new[]
        {
            new OcrTextBlock("139", 0.70, 120, 40, 90, 42),
            new OcrTextBlock("96", 0.70, 130, 95, 80, 42),
            new OcrTextBlock("95", 0.70, 135, 150, 80, 42)
        };
        var ocr = new OcrResult("live-shift.jpg", blocks, DateTimeOffset.UtcNow);

        var result = _parser.Parse(ocr, DateTimeOffset.Now, MeasurementPeriod.Morning);

        Assert.NotNull(result.Reading);
        Assert.Equal(139, result.Reading.Systolic);
        Assert.Equal(96, result.Reading.Diastolic);
        Assert.Equal(95, result.Reading.Pulse);
    }

    [Fact]
    public void Parse_WithSmallHeaderDigits_PrefersLargeDisplayRows()
    {
        var blocks = new[]
        {
            new OcrTextBlock("56", 0.60, 140, 20, 32, 12),
            new OcrTextBlock("134", 0.72, 120, 70, 92, 44),
            new OcrTextBlock("88", 0.72, 130, 125, 82, 44),
            new OcrTextBlock("40", 0.60, 135, 180, 75, 38)
        };
        var ocr = new OcrResult("live-header.jpg", blocks, DateTimeOffset.UtcNow);

        var result = _parser.Parse(ocr, DateTimeOffset.Now, MeasurementPeriod.Morning);

        Assert.NotNull(result.Reading);
        Assert.Equal(134, result.Reading.Systolic);
        Assert.Equal(88, result.Reading.Diastolic);
        Assert.Equal(40, result.Reading.Pulse);
    }

    [Fact]
    public void Parse_WithVideoDisplayRows_DoesNotShiftValuesDown()
    {
        var blocks = new[]
        {
            new OcrTextBlock("4265", 0.45, 120, 20, 60, 14),
            new OcrTextBlock("148", 0.74, 120, 70, 95, 44),
            new OcrTextBlock("97", 0.74, 130, 125, 82, 44),
            new OcrTextBlock("94", 0.74, 135, 180, 78, 44),
            new OcrTextBlock("48", 0.52, 230, 235, 50, 18)
        };
        var ocr = new OcrResult("live-video-regression.jpg", blocks, DateTimeOffset.UtcNow);

        var result = _parser.Parse(ocr, DateTimeOffset.Now, MeasurementPeriod.Evening);

        Assert.NotNull(result.Reading);
        Assert.Equal(148, result.Reading.Systolic);
        Assert.Equal(97, result.Reading.Diastolic);
        Assert.Equal(94, result.Reading.Pulse);
    }

    [Fact]
    public void Parse_WithImplausibleNumbers_ReturnsReadingAndWarning()
    {
        // Arrange
        var blocks = new[]
        {
            new OcrTextBlock("SYS 280", 0.99, 0, 0, 100, 30),
            new OcrTextBlock("DIA 40", 0.99, 0, 40, 100, 30),
            new OcrTextBlock("PULSE 100", 0.99, 0, 80, 100, 30)
        };
        var ocr = new OcrResult(
            "photo-implausible.jpg",
            blocks,
            DateTimeOffset.UtcNow
        );
        var timestamp = DateTimeOffset.Now;

        // Act
        var result = _parser.Parse(ocr, timestamp, MeasurementPeriod.Morning);

        // Assert
        Assert.NotNull(result.Reading);
        Assert.Single(result.Warnings);
        Assert.Contains("outside the expected pressure", result.Warnings[0]);
        Assert.Equal(280, result.Reading.Systolic);
        Assert.Equal(40, result.Reading.Diastolic);
        Assert.Equal(100, result.Reading.Pulse);
    }
}
