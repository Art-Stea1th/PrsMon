# Requirements

## MVP

- Record morning and evening blood pressure readings.
- Avoid manual number entry during the normal routine.
- Capture a photo of the monitor display from the mobile companion app.
- Run OCR on the phone and extract:
  - systolic pressure;
  - diastolic pressure;
  - pulse when visible;
  - capture timestamp;
  - morning or evening period.
- Store recognized readings locally on the phone if the PC is unavailable.
- Sync readings and source photos to the PC when both devices are reachable.
- Show an informative desktop dashboard with:
  - latest reading;
  - readings list;
  - chart by arbitrary date range;
  - morning/evening separation;
  - review queue for low-confidence OCR.

## Important UX Constraints

- Morning flow must be extremely short.
- The app should not require typing numbers immediately after measurement.
- A questionable OCR result should be reviewable later, not block capture.
- Raw photos must remain available for verification.

## Later

- Add WiFi or Bluetooth integrations for medical wearables and smart devices.
- Explore Omron Connect Create, Partner API, or BLE SDK only after MVP value is proven.
- Add trends, projections, reminders, and cautious advice.
- Add export for doctor visits.
- Add backups and optional encrypted archive.

## Explicit Non-Requirements

- No cloud account for MVP.
- No multi-user support.
- No medical diagnosis.
- No vector database unless a later feature requires semantic retrieval.
