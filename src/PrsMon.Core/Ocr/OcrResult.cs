namespace PrsMon.Core.Ocr;

public sealed record OcrResult(
    string SourcePhotoId,
    IReadOnlyList<OcrTextBlock> Blocks,
    DateTimeOffset RecognizedAt)
{
    public string FullText => string.Join(Environment.NewLine, Blocks.Select(block => block.Text));

    public double AverageConfidence => Blocks.Count == 0
        ? 0
        : Blocks.Average(block => block.Confidence);
}
