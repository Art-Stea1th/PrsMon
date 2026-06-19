using System.Globalization;
using System.Text.RegularExpressions;
using PrsMon.Core.Measurements;

namespace PrsMon.Core.Ocr;

public sealed partial class PressureOcrParser
{
    private static readonly string[] SystolicLabels = ["SYS", "SYSTOLIC", "SYST", "СИС"];
    private static readonly string[] DiastolicLabels = ["DIA", "DIASTOLIC", "DIAST", "ДИА"];
    private static readonly string[] PulseLabels = ["PUL", "PULSE", "HR", "BPM", "ПУЛЬС", "ПУЛ"];

    public MeasurementParseResult Parse(
        OcrResult ocr,
        DateTimeOffset measuredAt,
        MeasurementPeriod period)
    {
        ArgumentNullException.ThrowIfNull(ocr);

        var warnings = new List<string>();
        var blocks = ocr.Blocks
            .Where(block => !string.IsNullOrWhiteSpace(block.Text))
            .OrderBy(block => block.Y)
            .ThenBy(block => block.X)
            .ToArray();

        var fullText = NormalizeText(ocr.FullText);

        var slashReading = TryParseSlashPattern(fullText);
        var displayRows = TryParseDisplayRows(blocks);
        var sys = slashReading?.Systolic
            ?? displayRows?.Systolic
            ?? TryExtractLabeledValue(blocks, SystolicLabels)
            ?? TryExtractFromFullText(fullText, SystolicLabels);
        var dia = slashReading?.Diastolic
            ?? displayRows?.Diastolic
            ?? TryExtractLabeledValue(blocks, DiastolicLabels)
            ?? TryExtractFromFullText(fullText, DiastolicLabels);
        var pulse = slashReading?.Pulse
            ?? displayRows?.Pulse
            ?? TryExtractLabeledValue(blocks, PulseLabels)
            ?? TryExtractFromFullText(fullText, PulseLabels);

        if (sys is null || dia is null)
        {
            var spatial = TryParseSpatialNumbers(blocks);
            sys ??= spatial?.Systolic;
            dia ??= spatial?.Diastolic;
            pulse ??= spatial?.Pulse;
        }

        if (sys is null || dia is null)
        {
            var ordered = TryParseOrderedNumbers(fullText);
            sys ??= ordered?.Systolic;
            dia ??= ordered?.Diastolic;
            pulse ??= ordered?.Pulse;
        }

        if (sys is null || dia is null)
        {
            return new MeasurementParseResult(null, ["Could not find systolic and diastolic values."]);
        }

        if (sys <= dia)
        {
            (sys, dia) = (dia, sys);
            warnings.Add("Systolic and diastolic were swapped based on value order.");
        }

        var reading = new PressureReading(
            sys.Value,
            dia.Value,
            pulse,
            measuredAt,
            period,
            ocr.SourcePhotoId,
            ocr.AverageConfidence);

        if (!PressureRangePolicy.IsPlausible(reading))
        {
            warnings.Add("Recognized values are outside the expected pressure or pulse range.");
        }

        return new MeasurementParseResult(reading, warnings);
    }

    private static ParsedTriplet? TryParseSlashPattern(string fullText)
    {
        var match = SlashPatternRegex().Match(fullText);
        if (!match.Success)
        {
            return null;
        }

        if (!TryParseNumber(match.Groups["sys"].Value, out var sys)
            || !TryParseNumber(match.Groups["dia"].Value, out var dia))
        {
            return null;
        }

        int? pulse = match.Groups["pulse"].Success && TryParseNumber(match.Groups["pulse"].Value, out var parsedPulse)
            ? parsedPulse
            : null;

        return new ParsedTriplet(sys, dia, pulse);
    }

    private static int? TryExtractLabeledValue(IReadOnlyList<OcrTextBlock> blocks, string[] labels)
    {
        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];
            var text = NormalizeText(block.Text);

            foreach (var label in labels)
            {
                if (!text.Contains(label, StringComparison.Ordinal))
                {
                    continue;
                }

                var sameBlock = ExtractNumberNearLabel(text, label);
                if (sameBlock.HasValue)
                {
                    return sameBlock;
                }

                for (var next = index + 1; next < blocks.Count; next++)
                {
                    var candidate = blocks[next];
                    if (candidate.Y - block.Y > 120)
                    {
                        break;
                    }

                    var below = ExtractFirstPlausibleNumber(NormalizeText(candidate.Text));
                    if (below.HasValue)
                    {
                        return below;
                    }
                }
            }
        }

        return null;
    }

    private static int? TryExtractFromFullText(string fullText, string[] labels)
    {
        foreach (var label in labels)
        {
            var value = ExtractNumberNearLabel(fullText, label);
            if (value.HasValue)
            {
                return value;
            }
        }

        return null;
    }

    private static ParsedTriplet? TryParseSpatialNumbers(IReadOnlyList<OcrTextBlock> blocks)
    {
        var numbers = blocks
            .SelectMany(block => NumberRegex()
                .Matches(NormalizeText(block.Text))
                .Select(match => new NumberAtPosition(
                    int.Parse(match.Value, CultureInfo.InvariantCulture),
                    block.Y,
                    block.X)))
            .OrderBy(item => item.Y)
            .ThenBy(item => item.X)
            .ToArray();

        if (numbers.Length < 2)
        {
            return null;
        }

        foreach (var systolic in numbers.Where(item => item.Value is >= 60 and <= 260))
        {
            foreach (var diastolic in numbers.Where(item =>
                         item.Value is >= 35 and <= 160 && item.Value < systolic.Value))
            {
                var pulse = numbers
                    .Where(item => item.Value is >= 35 and <= 220 && item.Value != systolic.Value && item.Value != diastolic.Value)
                    .Select(item => (int?)item.Value)
                    .FirstOrDefault();

                return new ParsedTriplet(systolic.Value, diastolic.Value, pulse);
            }
        }

        return null;
    }

    private static ParsedTriplet? TryParseDisplayRows(IReadOnlyList<OcrTextBlock> blocks)
    {
        var numbers = blocks
            .SelectMany(block => NumberRegex()
                .Matches(NormalizeText(block.Text))
                .Select(match => new NumberAtPosition(
                    int.Parse(match.Value, CultureInfo.InvariantCulture),
                    block.Y,
                    block.X,
                    block.Width,
                    block.Height)))
            .Where(item => item.Value is >= 35 and <= 260)
            .ToArray();

        if (numbers.Length < 2)
        {
            return null;
        }

        var significantHeight = Math.Max(18, numbers.Max(item => item.Height) * 0.55);
        var rows = SelectRowRepresentatives(
            numbers.Where(item => item.Height >= significantHeight));

        if (rows.Length < 2)
        {
            rows = SelectRowRepresentatives(numbers);
        }

        for (var index = 0; index < rows.Length - 1; index++)
        {
            var sys = rows[index];
            var dia = rows[index + 1];
            if (sys.Value is < 80 or > 260
                || dia.Value is < 35 or > 160
                || sys.Value <= dia.Value)
            {
                continue;
            }

            int? pulse = null;
            if (index + 2 < rows.Length && rows[index + 2].Value is >= 35 and <= 220)
            {
                pulse = rows[index + 2].Value;
            }

            return new ParsedTriplet(sys.Value, dia.Value, pulse);
        }

        return null;
    }

    private static NumberAtPosition[] SelectRowRepresentatives(IEnumerable<NumberAtPosition> candidates)
    {
        var ordered = candidates
            .OrderBy(item => item.Y)
            .ThenBy(item => item.X)
            .ToArray();
        if (ordered.Length == 0)
        {
            return [];
        }

        var averageHeight = Math.Max(18, ordered.Average(item => item.Height));
        var rowThreshold = Math.Max(20, averageHeight * 0.8);
        var rows = new List<List<NumberAtPosition>>();
        foreach (var candidate in ordered)
        {
            var row = rows.FirstOrDefault(items => Math.Abs(items.Average(item => item.Y) - candidate.Y) <= rowThreshold);
            if (row is null)
            {
                rows.Add([candidate]);
            }
            else
            {
                row.Add(candidate);
            }
        }

        return rows
            .Select(row => row
                .OrderByDescending(item => item.Height * item.Width)
                .ThenBy(item => item.X)
                .First())
            .OrderBy(item => item.Y)
            .ToArray();
    }

    private static ParsedTriplet? TryParseOrderedNumbers(string fullText)
    {
        var numbers = NumberRegex()
            .Matches(fullText)
            .Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture))
            .ToArray();

        if (numbers.Length < 2)
        {
            return null;
        }

        for (var index = 0; index < numbers.Length - 1; index++)
        {
            var first = numbers[index];
            var second = numbers[index + 1];
            if (first is < 60 or > 260 || second is < 35 or > 160 || first <= second)
            {
                continue;
            }

            int? pulse = index + 2 < numbers.Length ? numbers[index + 2] : null;
            return new ParsedTriplet(first, second, pulse);
        }

        var pulseOnly = numbers.Length >= 3 ? numbers[2] : (int?)null;
        return new ParsedTriplet(numbers[0], numbers[1], pulseOnly);
    }

    private static int? ExtractNumberNearLabel(string text, string label)
    {
        var index = text.IndexOf(label, StringComparison.Ordinal);
        if (index < 0)
        {
            return null;
        }

        var tail = text[(index + label.Length)..];
        return ExtractFirstPlausibleNumber(tail);
    }

    private static int? ExtractFirstPlausibleNumber(string text)
    {
        foreach (Match match in NumberRegex().Matches(text))
        {
            if (TryParseNumber(match.Value, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static bool TryParseNumber(string raw, out int value)
    {
        value = 0;
        var normalized = NormalizeDigits(raw);
        return int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && normalized.Length is >= 2 and <= 3;
    }

    private static string NormalizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var upper = text.ToUpperInvariant();
        return OcrConfusionRegex().Replace(upper, static match =>
        {
            return match.Value switch
            {
                "O" or "Q" or "D" => "0",
                "I" or "L" or "|" => "1",
                "S" => "5",
                "B" => "8",
                "G" => "6",
                _ => match.Value
            };
        });
    }

    private static string NormalizeDigits(string text) =>
        NormalizeText(text).Replace(" ", string.Empty, StringComparison.Ordinal);

    [GeneratedRegex(@"(?<sys>\d{2,3})\s*/\s*(?<dia>\d{2,3})(?:\s*/\s*(?<pulse>\d{2,3}))?", RegexOptions.CultureInvariant)]
    private static partial Regex SlashPatternRegex();

    [GeneratedRegex(@"\d{2,3}", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(?<=[\d\s/])[OQDLISBG|](?=[\d\s/])", RegexOptions.CultureInvariant)]
    private static partial Regex OcrConfusionRegex();

    private sealed record ParsedTriplet(int Systolic, int Diastolic, int? Pulse);

    private sealed record NumberAtPosition(int Value, int Y, int X, int Width = 0, int Height = 0);
}
