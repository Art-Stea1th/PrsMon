# Data Model

## Core Entities

### PressureReading

Represents one recognized or confirmed measurement.

- `id`
- `systolic`
- `diastolic`
- `pulse`
- `measuredAt`
- `period`
- `sourcePhotoId`
- `confidence`
- `reviewStatus`
- `createdAt`
- `updatedAt`

### CapturedPhoto

Represents the original image captured on the phone or imported later.

- `id`
- `localPath`
- `sha256`
- `capturedAt`
- `deviceId`
- `syncedAt`

### OcrAttempt

Represents one OCR run against a photo.

- `id`
- `sourcePhotoId`
- `engine`
- `rawText`
- `averageConfidence`
- `recognizedAt`
- `parserVersion`

### SyncOutboxItem

Represents a pending phone-to-PC sync operation.

- `id`
- `kind`
- `payloadJson`
- `photoPath`
- `attemptCount`
- `nextAttemptAt`
- `lastError`
- `createdAt`

## Enums

### MeasurementPeriod

- `Unknown`
- `Morning`
- `Evening`

### ReviewStatus

- `Accepted`
- `NeedsReview`
- `Rejected`
- `Corrected`

## Persistence Notes

Use SQLite first on both devices:

- desktop database stores canonical readings;
- mobile database stores outbox and local capture history;
- photos are files, not blobs;
- photo hash is used for deduplication;
- OCR raw text is preserved for later parser improvements.

## Domain Rules

- Systolic must be greater than diastolic.
- Implausible values should be stored only as review-needed, not silently accepted.
- OCR confidence below the threshold should create a review item.
- Manual correction should preserve original OCR text and source photo.
