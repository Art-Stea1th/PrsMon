using Plugin.Maui.OCR;
using PrsMon.Core.Ocr;
using PrsMon.Infrastructure.Ocr;
using PrsMon.Infrastructure.Photos;
using System.Text.RegularExpressions;
using CoreOcrResult = PrsMon.Core.Ocr.OcrResult;

#if ANDROID
using Android.Graphics;
#endif

namespace PrsMon.Mobile.Services;

public sealed partial class PluginMauiPhotoTextRecognizer : IPhotoTextRecognizer
{
    private static readonly TimeSpan PhotoOcrTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LiveOcrTimeout = TimeSpan.FromMilliseconds(900);

    private bool _initialized;

    public async Task<CoreOcrResult> RecognizeAsync(CapturedPhoto photo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(photo);
        var imageData = await File.ReadAllBytesAsync(photo.LocalPath, cancellationToken);
        return await RecognizeBytesAsync(imageData, photo.Id, cancellationToken);
    }

    public async Task<CoreOcrResult> RecognizeBytesAsync(byte[] imageData, string sourceId, CancellationToken cancellationToken)
    {
        return await RecognizeBytesAsync(imageData, sourceId, RecognitionMode.Photo, cancellationToken);
    }

    public async Task<CoreOcrResult> RecognizeLiveBytesAsync(byte[] imageData, string sourceId, CancellationToken cancellationToken)
    {
        return await RecognizeBytesAsync(imageData, sourceId, RecognitionMode.Live, cancellationToken);
    }

    private async Task<CoreOcrResult> RecognizeBytesAsync(
        byte[] imageData,
        string sourceId,
        RecognitionMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imageData);

        if (!_initialized)
        {
            await OcrPlugin.Default.InitAsync(cancellationToken);
            _initialized = true;
        }

        var results = new List<CoreOcrResult>();
        foreach (var variant in CreateRecognitionVariants(imageData, mode))
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(mode == RecognitionMode.Live ? LiveOcrTimeout : PhotoOcrTimeout);

            Plugin.Maui.OCR.OcrResult pluginResult;
            try
            {
                pluginResult = await OcrPlugin.Default.RecognizeTextAsync(
                    variant.ImageData,
                    variant.TryHard,
                    timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                continue;
            }

            if (!pluginResult.Success)
            {
                continue;
            }

            var blocks = pluginResult.Elements
                .Select(element => new OcrTextBlock(
                    element.Text,
                    variant.Confidence,
                    (int)element.X,
                    (int)element.Y,
                    (int)element.Width,
                    (int)element.Height))
                .ToArray();

            if (blocks.Length == 0 && !string.IsNullOrWhiteSpace(pluginResult.AllText))
            {
                blocks = [new OcrTextBlock(pluginResult.AllText, variant.Confidence, 0, 0, 0, 0)];
            }

            if (blocks.Length > 0)
            {
                results.Add(new CoreOcrResult(sourceId, blocks, DateTimeOffset.UtcNow));
            }
        }

        if (results.Count == 0)
        {
            throw new InvalidOperationException("OCR could not recognize text in the photo.");
        }

        return results
            .OrderByDescending(ScoreResult)
            .ThenByDescending(result => result.Blocks.Count)
            .First();
    }

    private static IEnumerable<RecognitionVariant> CreateRecognitionVariants(byte[] original, RecognitionMode mode)
    {
#if ANDROID
        foreach (var processed in CreateAndroidDisplayVariants(original, mode))
        {
            yield return processed;
        }
#endif

        if (mode == RecognitionMode.Photo)
        {
            yield return new RecognitionVariant(original, 0.60, true);
        }
    }

    private static int ScoreResult(CoreOcrResult result)
    {
        var text = result.FullText.ToUpperInvariant();
        var numbers = NumberRegex().Matches(text).Count;
        var labelScore = 0;

        if (text.Contains("SYS", StringComparison.Ordinal) || text.Contains("SYST", StringComparison.Ordinal))
        {
            labelScore += 3;
        }

        if (text.Contains("DIA", StringComparison.Ordinal))
        {
            labelScore += 3;
        }

        if (text.Contains("PUL", StringComparison.Ordinal)
            || text.Contains("PULSE", StringComparison.Ordinal)
            || text.Contains("BPM", StringComparison.Ordinal))
        {
            labelScore += 2;
        }

        var slashScore = SlashLikeRegex().IsMatch(text) ? 4 : 0;
        return labelScore + slashScore + Math.Min(numbers, 4);
    }

#if ANDROID
    private static IEnumerable<RecognitionVariant> CreateAndroidDisplayVariants(byte[] imageData, RecognitionMode mode)
    {
        using var source = BitmapFactory.DecodeByteArray(imageData, 0, imageData.Length);
        if (source is null)
        {
            yield break;
        }

        if (mode == RecognitionMode.Photo)
        {
            var resizedFull = TryCreateResizedImage(source, 1300);
            if (resizedFull is not null)
            {
                yield return new RecognitionVariant(resizedFull, 0.72, false);
            }
        }

        var cropSpecs = mode == RecognitionMode.Live
            ? LiveCropSpecs()
            : PhotoCropSpecs();

        foreach (var cropSpec in cropSpecs)
        {
            var resizedCrop = TryCreateProcessedCrop(source, cropSpec, mode, Preprocessing.ResizeOnly);
            if (resizedCrop is not null)
            {
                yield return new RecognitionVariant(resizedCrop, cropSpec.Confidence, false);
            }

            var contrastCrop = TryCreateProcessedCrop(source, cropSpec, mode, Preprocessing.LcdContrast);
            if (contrastCrop is not null)
            {
                yield return new RecognitionVariant(contrastCrop, cropSpec.Confidence - 0.04, mode == RecognitionMode.Photo);
            }

            if (mode == RecognitionMode.Live)
            {
                continue;
            }
        }
    }

    private static byte[]? TryCreateProcessedCrop(
        Bitmap source,
        CropSpec spec,
        RecognitionMode mode,
        Preprocessing preprocessing)
    {
        try
        {
            var left = Clamp((int)Math.Round(source.Width * spec.Left), 0, source.Width - 1);
            var top = Clamp((int)Math.Round(source.Height * spec.Top), 0, source.Height - 1);
            var cropWidth = Clamp((int)Math.Round(source.Width * spec.Width), 1, source.Width - left);
            var cropHeight = Clamp((int)Math.Round(source.Height * spec.Height), 1, source.Height - top);

            using var crop = Bitmap.CreateBitmap(source, left, top, cropWidth, cropHeight);
            var maxWidth = mode == RecognitionMode.Live ? 640 : 1100;
            var scale = mode == RecognitionMode.Live
                ? Math.Min(1.0, (double)maxWidth / crop.Width)
                : Math.Min(1.0, (double)maxWidth / crop.Width);
            var targetWidth = Math.Max(1, (int)Math.Round(crop.Width * scale));
            var targetHeight = Math.Max(1, (int)Math.Round(crop.Height * scale));

            using var resized = targetWidth == crop.Width && targetHeight == crop.Height
                ? crop.Copy(Bitmap.Config.Argb8888!, false)
                : Bitmap.CreateScaledBitmap(crop, targetWidth, targetHeight, true);
            if (resized is null)
            {
                return null;
            }

            if (preprocessing == Preprocessing.ResizeOnly)
            {
                using var resizedStream = new MemoryStream();
                resized.Compress(Bitmap.CompressFormat.Jpeg!, 90, resizedStream);
                return resizedStream.ToArray();
            }

            using var output = Bitmap.CreateBitmap(resized.Width, resized.Height, Bitmap.Config.Argb8888!);
            ApplyLcdContrast(resized, output);

            using var stream = new MemoryStream();
            output.Compress(Bitmap.CompressFormat.Jpeg!, 88, stream);
            return stream.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? TryCreateResizedImage(Bitmap source, int maxWidth)
    {
        try
        {
            var scale = Math.Min(1.0, (double)maxWidth / source.Width);
            var targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
            var targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));

            using var resized = targetWidth == source.Width && targetHeight == source.Height
                ? source.Copy(Bitmap.Config.Argb8888!, false)
                : Bitmap.CreateScaledBitmap(source, targetWidth, targetHeight, true);
            if (resized is null)
            {
                return null;
            }

            using var stream = new MemoryStream();
            resized.Compress(Bitmap.CompressFormat.Jpeg!, 86, stream);
            return stream.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static void ApplyLcdContrast(Bitmap source, Bitmap output)
    {
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                var pixel = source.GetPixel(x, y);
                var gray = (int)((Android.Graphics.Color.GetRedComponent(pixel) * 0.299)
                    + (Android.Graphics.Color.GetGreenComponent(pixel) * 0.587)
                    + (Android.Graphics.Color.GetBlueComponent(pixel) * 0.114));

                // LCD digits are low-contrast. Push mid-tones apart without inverting the display.
                var boosted = Clamp((int)Math.Round((gray - 105) * 2.0 + 128), 0, 255);
                boosted = boosted > 190 ? 255 : boosted < 55 ? 0 : boosted;
                output.SetPixel(x, y, Android.Graphics.Color.Rgb(boosted, boosted, boosted));
            }
        }
    }

    private static CropSpec[] LiveCropSpecs() =>
    [
        new(0.16, 0.12, 0.68, 0.58, 0.99),
        new(0.22, 0.16, 0.56, 0.50, 0.94)
    ];

    private static CropSpec[] PhotoCropSpecs() =>
    [
        new(0.08, 0.08, 0.84, 0.72, 0.98),
        new(0.14, 0.10, 0.72, 0.66, 0.94),
        new(0.20, 0.15, 0.60, 0.54, 0.90)
    ];

    private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));
#endif

    [GeneratedRegex(@"\d{2,3}", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"\d{2,3}\s*[/\\-]\s*\d{2,3}", RegexOptions.CultureInvariant)]
    private static partial Regex SlashLikeRegex();

    private enum RecognitionMode
    {
        Photo,
        Live
    }

    private sealed record RecognitionVariant(byte[] ImageData, double Confidence, bool TryHard);

#if ANDROID
    private enum Preprocessing
    {
        ResizeOnly,
        LcdContrast
    }

    private sealed record CropSpec(double Left, double Top, double Width, double Height, double Confidence);
#endif
}
