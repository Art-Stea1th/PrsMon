using PrsMon.Core.Ocr;
using PrsMon.Infrastructure.Photos;

namespace PrsMon.Infrastructure.Ocr;

public interface IPhotoTextRecognizer
{
    Task<OcrResult> RecognizeAsync(CapturedPhoto photo, CancellationToken cancellationToken);

    Task<OcrResult> RecognizeBytesAsync(byte[] imageData, string sourceId, CancellationToken cancellationToken);
}
