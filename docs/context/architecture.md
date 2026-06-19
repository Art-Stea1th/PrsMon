# Architecture

## Projects

- `src/PrsMon.Core` contains domain models and pure rules. It must not depend on UI, storage, OCR SDKs, or networking.
- `src/PrsMon.Infrastructure` contains abstractions and adapters for storage, OCR, photos, and sync.
- `Desktop/PrsMon.Desktop` is the WPF dashboard and review surface.
- `Mobile/PrsMon.Mobile` is the MAUI Android companion used for capture, OCR, local queueing, and sync.
- `tests/PrsMon.Core.Tests` covers pure domain rules first.

## Data Flow

```mermaid
flowchart LR
    monitor["Blood pressure monitor"] --> mobile["PrsMon.Mobile"]
    mobile --> ocr["On-device OCR"]
    ocr --> parser["PressureOcrParser"]
    parser --> outbox["Local Sync Folder"]
    outbox -->|"File Sync (e.g. Syncthing/OneDrive)"| cloud["Cloud Folder: E:\Health\PrsMonCloud"]
    cloud -->|"FileSystemWatcher"| desktopDb["Desktop Database (SQLite)"]
    desktopDb --> dashboard["PrsMon.Desktop"]
```

## Boundaries

- Mobile owns capture speed and offline queueing.
- Desktop owns long-term data, review, charts, exports, and richer analysis.
- Core owns measurement semantics, plausibility checks, and OCR parsing.
- Infrastructure owns replaceable implementation details.

## Storage Direction

Use SQLite first. The data is structured, relational, and small. Store photos as files and persist paths, hashes, timestamps, OCR confidence, and review status in the database.
