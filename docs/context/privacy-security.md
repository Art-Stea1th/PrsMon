# Privacy And Security

PrsMon handles personal health data. Treat photos and readings as sensitive by default.

## Rules

- Do not commit real photos.
- Do not commit local databases.
- Do not commit API keys, pairing tokens, or device identifiers.
- Keep source photos local unless the user explicitly exports them.
- Preserve source photos for verification, but make deletion/export possible later.

## Repository Safeguards

`.gitignore` excludes:

- `photos/*`
- `data/*`
- build artifacts and logs

Only `.gitkeep` placeholders are tracked in those directories.

## Local Storage

MVP can use plain SQLite for personal local use.

Later options:

- SQLCipher or encrypted SQLite;
- Windows DPAPI for local secrets;
- Android Keystore for pairing token;
- encrypted export archive.

## Sync Security

The desktop sync API should not trust the network by default.

Minimum expected controls:

- local pairing token;
- idempotency keys;
- explicit LAN binding;
- no internet exposure;
- logs without raw health values where possible.

## Medical Safety

The app must not present itself as a diagnostic tool.

Allowed MVP language:

- "trend";
- "reading";
- "review needed";
- "outside configured range".

Avoid authoritative diagnosis language until rules are medically reviewed.
