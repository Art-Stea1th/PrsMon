# Vision

PrsMon is a personal blood pressure journal built for a low-friction morning and evening routine.

## Primary Workflow

1. Measure pressure with a physical monitor.
2. Capture the monitor display with the mobile companion app.
3. Recognize SYS, DIA, and pulse on the phone.
4. Store the reading locally if the PC is unavailable.
5. Sync readings and source photos to the PC when reachable.
6. Review trends, charts, and uncertain OCR results on the desktop.

## Design Goals

- Minimize manual entry.
- Preserve source photos for later verification.
- Keep personal medical data local-first.
- Make questionable recognition explicit instead of silently accepting bad data.
- Keep the architecture open for future device integrations over WiFi, Bluetooth, or vendor APIs.

## Non-Goals For The MVP

- Medical diagnosis.
- Cloud-first storage.
- Omron API integration.
- Predictions and advice.
- Multi-user clinical workflows.
