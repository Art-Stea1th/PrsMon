namespace PrsMon.Core.Ocr;

public sealed record OcrTextBlock(
    string Text,
    double Confidence,
    int X,
    int Y,
    int Width,
    int Height);
