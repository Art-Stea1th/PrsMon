# OCR Strategy

## First OCR Engine

Use Google ML Kit Text Recognition on Android.

Reasons:

- on-device recognition;
- fast enough for a capture workflow;
- no custom model needed before collecting a real photo dataset;
- keeps personal health photos off cloud OCR services.

## Capture Flow

1. Open the mobile companion.
2. Capture the pressure monitor display.
3. Store the original photo locally.
4. Run OCR.
5. Parse candidate numbers.
6. Show a short confirmation state:
   - accepted automatically when confidence and plausibility are good;
   - queued for later review when uncertain.
7. Add a sync outbox item.

## Parsing Direction

Initial parser can be simple:

- collect numeric groups from recognized text;
- infer `SYS`, `DIA`, and `Pulse` by order and plausible ranges;
- mark ambiguous results for review.

Later parser should use display layout:

- bounding boxes;
- expected vertical order;
- labels such as `SYS`, `DIA`, `PUL`;
- per-monitor templates.

## Data To Keep

Always preserve:

- source photo id;
- OCR raw text;
- OCR blocks and bounding boxes;
- average confidence;
- parser version;
- final accepted or corrected reading.

This makes it possible to improve OCR parsing later without losing ground truth.

## Quality Threshold

Start with `0.85` confidence threshold in domain code. Tune only after real photos exist.

## Later

- Add image pre-processing if ML Kit struggles:
  - crop to display;
  - contrast normalization;
  - perspective correction;
  - glare handling.
- Add manual correction screen on desktop.
- Create a small labeled dataset from corrections.
