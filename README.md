![PrsMon desktop dashboard showing pressure history, trend chart, selected measurement tooltip, and record details](docs/assets/prsmon-dashboard.png)

# PrsMon

PrsMon is a local-first personal blood pressure monitoring system. It pairs a .NET MAUI Android companion with a Windows WPF desktop dashboard so routine measurements can be captured, checked, synchronized, and reviewed without turning a simple morning/evening habit into spreadsheet work.

The project is built around one idea: measure, point, confirm, forget. The phone handles capture and OCR close to the monitor; the desktop keeps the long-term journal, charting, exports, and richer review tools.

> PrsMon is not a medical diagnosis tool. It stores measurements, preserves context, and helps review trends. Medical interpretation and treatment decisions belong to qualified clinicians.

## Highlights

- Android companion app for live scanning, photo capture, manual correction, local history, language selection, and accent color selection.
- Windows desktop dashboard with SQLite storage, trend charts, selected-point details, edit/confirm actions, XML/PDF export entry points, theme selection, localization, and custom dark UI styling.
- Local-first sync model: readings stay on the phone when the PC is unavailable, then sync over the home network or through the USB outbox path.
- OCR parser shared through `PrsMon.Core`, with plausibility checks for systolic, diastolic, and pulse readings.
- Source photos can be preserved with readings so uncertain OCR results can be checked later.
- Repository keeps generated builds, local databases, runtime photos, and development scratch files out of commits.

## Desktop Review

The desktop app is the main review surface. It imports synchronized readings, stores them in SQLite, highlights the selected measurement in both the history list and chart, and exposes the values for confirmation or correction.

![Animated desktop chart interaction showing selected readings and tooltips](docs/assets/desktop-chart-interaction.gif)

The chart is rendered as a custom WPF dashboard component with separate series for systolic, diastolic, and pulse. It supports range selection, hover/selection tooltips, and visual synchronization with the measurement detail panel.

## Mobile Companion

The mobile app is designed for quick capture near the blood pressure monitor. It does not require the desktop to be online at capture time: readings can be saved locally, corrected manually, and synchronized later.

<p align="center">
  <img src="docs/assets/mobile-home-dashboard.png" alt="Mobile home dashboard with trend chart and last reading" width="210" />
  <img src="docs/assets/mobile-live-scan.png" alt="Mobile live scan screen with detected SYS DIA and pulse values" width="210" />
  <img src="docs/assets/mobile-photo-capture.png" alt="Mobile photo capture screen with OCR values" width="210" />
  <img src="docs/assets/mobile-history.png" alt="Mobile history screen with synchronized and queued readings" width="210" />
</p>

Live scan waits for a monitor-like display before running OCR, requires all three values before confirmation, and lets every value be edited directly when recognition is wrong.

![Animated mobile live camera preview showing monitor alignment and OCR detection](docs/assets/mobile-live-preview.gif)

![Animated mobile live scan confirmation flow](docs/assets/mobile-live-confirmation.gif)

## Workflow

1. Measure blood pressure with a physical monitor.
2. Open the mobile companion and choose live scan or photo capture.
3. Confirm or edit SYS, DIA, and pulse before saving.
4. Let the phone sync automatically when the trusted desktop is reachable, or use the USB outbox path when needed.
5. Review trends, individual readings, source photos, and exports on the desktop.

## Architecture

```text
Mobile/PrsMon.Mobile       .NET MAUI Android app: capture, OCR, local queue, sync
Desktop/PrsMon.Desktop     WPF Windows app: dashboard, charts, import, review
src/PrsMon.Core            Domain models, pressure policies, OCR parsing logic
src/PrsMon.Infrastructure  SQLite storage, sync envelopes, file/photo abstractions
tests/PrsMon.Core.Tests    Unit tests for parser, policies, sync DTOs, and live scan state
docs/                      Project documentation and README image assets
build/                     Local publish output placeholders; generated contents ignored
data/                      Local SQLite runtime data placeholder; generated DB ignored
photos/                    Local photo archive placeholder; runtime photos ignored
```

Core rules are kept separate from UI code so parsing, pressure range policy, sync payloads, and live-scan state can be tested without MAUI, WPF, camera hardware, or desktop storage.

## Sync Model

PrsMon supports two local sync paths:

- Home network sync discovers or remembers the desktop and sends confirmed readings when it is reachable.
- USB sync mirrors pending readings into the Android public outbox so the desktop can import them through the wired path.

The mobile app keeps unsynchronized measurements in local SQLite and drains the pending queue when connectivity changes or the user requests sync. The desktop stores imported measurements in SQLite and archives associated photos as files.

## OCR And Review

The current OCR path uses `Plugin.Maui.OCR`/Google ML Kit through the mobile app and parses candidate text with `PressureOcrParser`. Because LCD seven-segment digits can be hostile to general OCR, the app treats recognition as a draft: pulse is not ignored, all three values matter, and manual correction is available from the capture screens.

The safest behavior is explicit review:

- incomplete live readings disappear instead of becoming stale measurements;
- complete readings open a confirmation/edit flow;
- saved records can still be corrected in the desktop details panel.

## Build

Use the repository root as the working directory.

```powershell
dotnet test tests\PrsMon.Core.Tests\PrsMon.Core.Tests.csproj
```

```powershell
dotnet publish Desktop\PrsMon.Desktop\PrsMon.Desktop.csproj -c Debug -o build\windows
```

```powershell
dotnet publish Mobile\PrsMon.Mobile\PrsMon.Mobile.csproj -f net10.0-android -c Debug -p:AndroidPackageFormat=apk -o build\android
```

Install the Android APK during local development:

```powershell
adb install -r -d build\android\com.artstea1th.prsmon-Signed.apk
```

## Privacy

Blood pressure readings and source photos are personal health data. Generated databases, sync keys, APKs, publish folders, runtime photos, and local development notes are intentionally ignored. Review exports before sharing them.
