# Next Steps

## Environment

1. Add `C:\Program Files\dotnet` to `PATH` for convenient terminal use.
2. Add Android platform tools to `PATH`.
3. Connect an Android phone or configure an emulator before mobile deployment.

## Implementation Order

1. Add SQLite persistence contracts and migrations.
2. Build the desktop sync endpoint.
3. Implement mobile capture with `MediaPicker`.
4. Add ML Kit OCR adapter on Android.
5. Implement mobile outbox and retry sync.
6. Build the desktop dashboard:
   - latest reading card;
   - morning/evening timeline;
   - chart by arbitrary date range;
   - OCR review queue.
7. Add import/export and backups.

## Quality Bar

- Domain rules get unit tests first.
- Persistence and sync get integration tests.
- OCR parsing must keep source text and confidence for review.
- Personal photos stay out of git by default.
