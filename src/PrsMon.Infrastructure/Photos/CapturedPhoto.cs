namespace PrsMon.Infrastructure.Photos;

public sealed record CapturedPhoto(
    string Id,
    string LocalPath,
    string Sha256,
    DateTimeOffset CapturedAt);
