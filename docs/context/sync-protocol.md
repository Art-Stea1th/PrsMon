# Sync Protocol

## Direction

The mobile app outputs measurements and captured photos to a synchronized directory. The desktop app monitors the "Cloud" inbox directory (`E:\Health\PrsMonCloud`) located on the system's largest disk and automatically imports incoming data.

## MVP Transport (File-Based InBox)

Instead of LAN-based HTTP REST endpoints, sync operates on file exchange:

1. **Mobile Export:** The mobile app saves readings as a small JSON file containing metadata (e.g. `reading_{id}.json`) accompanied by the original display photo (e.g. `photo_{hash}.jpg`) to its synced directory.
2. **Sync Layer:** Any general directory sync tool (Syncthing, OneDrive, Dropbox, or a direct SMB/network share) mirrors these files into `E:\Health\PrsMonCloud`.
3. **Desktop Import:** The desktop app runs a `FileSystemWatcher` on `E:\Health\PrsMonCloud`. When a new `.json` file is detected:
   - It parses the JSON reading;
   - It reads the accompanying photo;
   - It imports the record into its local SQLite database;
   - It moves the photo to a secure long-term local archive (keeping `E:\Health\PrsMonCloud` clean);
   - It deletes or archives the processed `.json` file from the inbox.

## File Schemas

### JSON Reading Metadata (`reading_{id}.json`)

```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "systolic": 120,
  "diastolic": 80,
  "pulse": 68,
  "measuredAt": "2026-06-14T08:15:00+03:00",
  "period": "Morning",
  "confidence": 0.95,
  "photoFileName": "photo_a2b3c4d5.jpg",
  "deviceId": "my-phone-android"
}
```

## Idempotency and Deduplication

The desktop app maintains strict safety:

- **Deduplication by Hash:** Photos are verified using a SHA256 hash. If a photo file with an identical hash already exists in the desktop archive, the file is not duplicated, and the database reading links to the existing photo ID.
- **Deduplication by ID:** If a JSON reading with an already imported `id` arrives, the desktop updates the existing entry or safely discards the duplicate.
- **Clean InBox:** After a successful database transaction and file archive, the desktop app removes the processed files from the `E:\Health\PrsMonCloud` inbox to prevent reprocessing and keep the directory clear.

