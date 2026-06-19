using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;
using PrsMon.Core.Measurements;
using PrsMon.Core.Ocr;
using PrsMon.Infrastructure.Ocr;
using PrsMon.Mobile.Services;

namespace PrsMon.Mobile.Views;

public partial class ScanPage : ContentPage
{
    private const int StableFramesRequired = 2;
    private static readonly TimeSpan ScanInterval = TimeSpan.FromMilliseconds(333);
    private static readonly TimeSpan AutoResumeDelay = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DuplicateReadingWindow = TimeSpan.FromMinutes(10);

    private readonly IPhotoTextRecognizer _recognizer;
    private readonly PressureOcrParser _parser = new();
    private readonly LiveScanStateTracker _liveState = new(StableFramesRequired);
    private readonly MobileSyncService _sync = new();

    private CancellationTokenSource? _scanLoopCts;
    private Task? _scanLoopTask;
    private bool _isProcessingFrame;
    private bool _isLocked;
    private bool _isVisible;
    private PressureReading? _lastSavedReading;
    private PressureReading? _currentReading;
    private byte[]? _lastFrameImageData;
    private DateTimeOffset _lastSavedAt = DateTimeOffset.MinValue;
    private int _scanAttemptCount;

    public ScanPage()
    {
#if ANDROID
        _recognizer = new PluginMauiPhotoTextRecognizer();
#else
        throw new PlatformNotSupportedException("PrsMon.Mobile currently supports Android only.");
#endif
        InitializeComponent();
        CameraPreview.Loaded += OnCameraPreviewLoaded;
        ApplyLanguageText();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _isVisible = true;
        ApplyLanguageText();

        if (!await EnsureCameraPermissionAsync())
        {
            SetStatus(T("Camera permission is required for live scan.", "Для live-скана нужно разрешение камеры."));
            return;
        }

        await StartScanLoopWhenReadyAsync();
    }

    protected override void OnDisappearing()
    {
        _isVisible = false;
        StopScanLoop();
        base.OnDisappearing();
    }

    private async void OnCameraPreviewLoaded(object? sender, EventArgs e)
    {
        if (_isVisible)
        {
            await StartScanLoopWhenReadyAsync();
        }
    }

    private async Task StartScanLoopWhenReadyAsync()
    {
        if (_scanLoopCts is not null)
        {
            return;
        }

        if (!await WaitForCameraHandlerAsync())
        {
            SetStatus(T("Camera is not ready yet. Reopen Scan or tap Scan Frame Now.", "Камера ещё не готова. Откройте скан снова или нажмите Сканировать кадр."));
            return;
        }

        await StartScanLoopAsync();
    }

    private async Task StartScanLoopAsync()
    {
        StopScanLoop();
        ResetStability();
        _isLocked = false;
        AutoSaveLabel.Text = T("AUTO-SAVE ARMED", "АВТОСОХРАНЕНИЕ ГОТОВО");
        RescanButton.IsVisible = false;
        SetStatus(T("Aim at SYS / DIA / PULSE on the display", "Наведите на SYS / DIA / PULSE на дисплее"));

        _scanLoopCts = new CancellationTokenSource();
        var token = _scanLoopCts.Token;

        try
        {
            var cameras = await CameraPreview.GetAvailableCameras(token);
            CameraPreview.SelectedCamera = cameras.FirstOrDefault(camera => camera.Position == CameraPosition.Rear)
                ?? cameras.FirstOrDefault();
            CameraPreview.ZoomFactor = CameraPreview.SelectedCamera?.MinimumZoomFactor ?? 1;

            await CameraPreview.StartCameraPreview(token);
            SetStatus(string.Format(T("Camera ready: {0}", "Камера готова: {0}"), CameraPreview.SelectedCamera?.Name ?? T("default", "по умолчанию")));
        }
        catch (Exception ex)
        {
            SetStatus(string.Format(T("Camera error: {0}", "Ошибка камеры: {0}"), ex.Message));
            return;
        }

        _scanLoopTask = RunScanLoopAsync(token);
    }

    private async Task RunScanLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(ScanInterval, token);

                if (_isLocked || _isProcessingFrame)
                {
                    continue;
                }

                _isProcessingFrame = true;
                await ProcessFrameAsync(token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                SetStatus(string.Format(T("Scan error: {0}", "Ошибка скана: {0}"), ex.Message));
            }
            finally
            {
                _isProcessingFrame = false;
            }
        }
    }

    private async Task ProcessFrameAsync(CancellationToken token)
    {
        _scanAttemptCount++;
        SetStatus(string.Format(T("OCR frame #{0}: capturing...", "OCR кадр #{0}: снимаю..."), _scanAttemptCount));

        await using var imageStream = await CameraPreview.CaptureImage(token);
        using var memory = new MemoryStream();
        await imageStream.CopyToAsync(memory, token);
        var imageData = memory.ToArray();
        _lastFrameImageData = imageData;

        if (!LooksLikeMonitorDisplay(imageData))
        {
            SetStatus(string.Format(T("OCR frame #{0}: no monitor-like display in frame", "OCR кадр #{0}: в кадре нет похожего дисплея тонометра"), _scanAttemptCount));
            ClearTransientReading();
            return;
        }

        SetStatus(string.Format(T("OCR frame #{0}: recognizing {1} KB...", "OCR кадр #{0}: распознаю {1} КБ..."), _scanAttemptCount, imageData.Length / 1024));

        OcrResult ocrResult;
        try
        {
            ocrResult = _recognizer is PluginMauiPhotoTextRecognizer pluginRecognizer
                ? await pluginRecognizer.RecognizeLiveBytesAsync(imageData, "live-scan", token)
                : await _recognizer.RecognizeBytesAsync(imageData, "live-scan", token);
        }
        catch (Exception ex)
        {
            SetStatus(string.Format(T("OCR frame #{0}: no text ({1})", "OCR кадр #{0}: текста нет ({1})"), _scanAttemptCount, ex.Message));
            ClearTransientReading();
            return;
        }

        var parseResult = _parser.Parse(ocrResult, DateTimeOffset.Now, GetCurrentPeriod());
        if (parseResult.Reading is null)
        {
            var rawText = Shorten(ocrResult.FullText);
            var warning = parseResult.Warnings.FirstOrDefault();
            SetStatus(string.IsNullOrWhiteSpace(rawText)
                ? string.Format(T("OCR frame #{0}: no usable numbers", "OCR кадр #{0}: нет подходящих чисел"), _scanAttemptCount)
                : string.Format(T("OCR frame #{0}: {1}{2}", "OCR кадр #{0}: {1}{2}"), _scanAttemptCount, rawText, warning is null ? string.Empty : $" ({warning})"));
            ClearTransientReading();
            return;
        }

        var reading = parseResult.Reading;
        if (!PressureRangePolicy.IsPlausible(reading))
        {
            var rawText = Shorten(ocrResult.FullText);
            SetStatus(string.IsNullOrWhiteSpace(rawText)
                ? string.Format(T("OCR frame #{0}: implausible values", "OCR кадр #{0}: неправдоподобные значения"), _scanAttemptCount)
                : string.Format(T("OCR frame #{0}: {1} (implausible)", "OCR кадр #{0}: {1} (неправдоподобно)"), _scanAttemptCount, rawText));
            ClearTransientReading();
            return;
        }

        UpdateReadingLabels(reading);
        _currentReading = reading;

        if (reading.Pulse is null)
        {
            _liveState.ObserveReading(reading);
            AutoSaveLabel.Text = T("PULSE MISSING", "НЕТ ПУЛЬСА");
            SetStatus(string.Format(T("Detected {0}/{1}, but pulse is missing. Tap PULSE or Enter Values Manually.", "Найдено {0}/{1}, но нет пульса. Нажмите PULSE или Ввести вручную."), reading.Systolic, reading.Diastolic));
            return;
        }

        var observation = _liveState.ObserveReading(reading);

        SetStatus(string.Format(T("Detected {0}/{1}: {2}/{3}, pulse {4}", "Найдено {0}/{1}: {2}/{3}, пульс {4}"), observation.StableFrameCount, StableFramesRequired, reading.Systolic, reading.Diastolic, reading.Pulse?.ToString() ?? T("required", "обязателен")));

        if (!observation.IsStable)
        {
            return;
        }

        _isLocked = true;
        await ConfirmDetectedReadingAsync(reading, imageData, token);
    }

    private async Task ConfirmDetectedReadingAsync(PressureReading reading, byte[] imageData, CancellationToken token)
    {
        _lastFrameImageData = imageData;
        _currentReading = reading;
        UpdateReadingLabels(reading);
        AutoSaveLabel.Text = T("CONFIRM VALUES", "ПОДТВЕРДИТЕ");

        while (_currentReading is not null)
        {
            var saveAction = T("Save", "Сохранить");
            var editSysAction = T("Edit SYS", "Изменить SYS");
            var editDiaAction = T("Edit DIA", "Изменить DIA");
            var editPulseAction = T("Edit PULSE", "Изменить ПУЛЬС");
            var manualAction = T("Enter manually", "Ввести вручную");

            var action = await DisplayActionSheetAsync(
                string.Format(T("Detected {0}/{1}, pulse {2}", "Распознано {0}/{1}, пульс {2}"), _currentReading.Systolic, _currentReading.Diastolic, _currentReading.Pulse?.ToString() ?? T("n/a", "н/д")),
                T("Cancel", "Отмена"),
                null,
                saveAction,
                editSysAction,
                editDiaAction,
                editPulseAction,
                manualAction);

            if (action == saveAction)
            {
                await SaveRecognizedReadingAsync(_currentReading, imageData, token);
                return;
            }

            if (action == editSysAction || action == editDiaAction || action == editPulseAction)
            {
                var field = action == editSysAction ? "SYS" : action == editDiaAction ? "DIA" : "PULSE";
                var edited = await PromptSingleValueEditAsync(_currentReading, field);
                if (edited is not null)
                {
                    _currentReading = edited;
                    UpdateReadingLabels(edited);
                }

                continue;
            }

            if (action == manualAction)
            {
                var manualReading = await PromptManualValuesAsync(DateTimeOffset.Now);
                if (manualReading is not null)
                {
                    await SaveManualReadingAsync(manualReading, imageData, token);
                    return;
                }

                continue;
            }

            break;
        }

        AutoSaveLabel.Text = T("CANCELLED", "ОТМЕНЕНО");
        SetStatus(T("Reading was not saved. Aim again or enter values manually.", "Измерение не сохранено. Наведите снова или введите вручную."));
        await ResumeAfterAutoSaveAsync(token);
    }

    private async Task SaveRecognizedReadingAsync(PressureReading reading, byte[] imageData, CancellationToken token)
    {
        if (IsDuplicateOfLastSaved(reading))
        {
            AutoSaveLabel.Text = T("ALREADY SAVED", "УЖЕ СОХРАНЕНО");
            SetStatus(T("Same reading already saved. Keep aiming for a new reading.", "Такое измерение уже сохранено. Наведите на новое значение."));
            await ResumeAfterAutoSaveAsync(token);
            return;
        }

        try
        {
            SetBusy(true);
            AutoSaveLabel.Text = T("SAVING...", "СОХРАНЯЮ...");
            var tempPath = Path.Combine(FileSystem.CacheDirectory, $"scan_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}.jpg");
            await File.WriteAllBytesAsync(tempPath, imageData, token);

            var savedReading = reading with { SourcePhotoId = Path.GetFileName(tempPath) };
            var syncResult = await _sync.SyncOrQueueAsync(savedReading, tempPath, token);
            if (syncResult.QueuedLocally)
            {
                await new PhotoArchiveService().SaveAsync(tempPath, savedReading, token);
            }

            _lastSavedReading = savedReading;
            _lastSavedAt = DateTimeOffset.Now;

            TryVibrate();
            AutoSaveLabel.Text = syncResult.SentToDesktop ? T("SYNCED", "СИНХРОНИЗИРОВАНО") : T("QUEUED", "В ОЧЕРЕДИ");
            SetStatus(syncResult.SentToDesktop
                ? string.Format(T("Sent to desktop: {0}/{1}, pulse {2}", "Отправлено на ПК: {0}/{1}, пульс {2}"), savedReading.Systolic, savedReading.Diastolic, savedReading.Pulse?.ToString() ?? T("n/a", "н/д"))
                : string.Format(T("Saved on phone, pending desktop sync: {0}/{1}, pulse {2}", "Сохранено на телефоне, ждёт синхронизации с ПК: {0}/{1}, пульс {2}"), savedReading.Systolic, savedReading.Diastolic, savedReading.Pulse?.ToString() ?? T("n/a", "н/д")));
            await ResumeAfterAutoSaveAsync(token);
        }
        catch (Exception ex)
        {
            AutoSaveLabel.Text = T("SAVE FAILED", "СОХРАНЕНИЕ НЕ УДАЛОСЬ");
            SetStatus(string.Format(T("Save failed: {0}", "Ошибка сохранения: {0}"), ex.Message));
            await ResumeAfterAutoSaveAsync(token);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnRescanClicked(object? sender, EventArgs e)
    {
        if (_isProcessingFrame)
        {
            return;
        }

        try
        {
            _isProcessingFrame = true;
            _isLocked = false;
            await ProcessFrameAsync(_scanLoopCts?.Token ?? CancellationToken.None);
        }
        finally
        {
            _isProcessingFrame = false;
        }
    }

    private async void OnManualEntryClicked(object? sender, EventArgs e)
    {
        if (_isProcessingFrame)
        {
            return;
        }

        try
        {
            _isProcessingFrame = true;
            _isLocked = true;
            SetBusy(true);
            AutoSaveLabel.Text = T("MANUAL ENTRY", "РУЧНОЙ ВВОД");
            SetStatus(T("Capturing current frame for manual values...", "Снимаю текущий кадр для ручного ввода..."));

            var imageData = await CaptureCurrentFrameAsync(_scanLoopCts?.Token ?? CancellationToken.None);
            var reading = await PromptManualValuesAsync(DateTimeOffset.Now);
            if (reading is null)
            {
                SetStatus(T("Manual entry cancelled.", "Ручной ввод отменён."));
                AutoSaveLabel.Text = T("AUTO-SAVE ARMED", "АВТОСОХРАНЕНИЕ ГОТОВО");
                _isLocked = false;
                return;
            }

            _lastFrameImageData = imageData;
            _currentReading = reading;
            UpdateReadingLabels(reading);
            await SaveManualReadingAsync(reading, imageData, _scanLoopCts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            AutoSaveLabel.Text = T("MANUAL FAILED", "РУЧНОЙ ВВОД НЕ УДАЛСЯ");
            await DisplayAlertAsync(T("Manual entry failed", "Ошибка ручного ввода"), ex.Message, T("OK", "ОК"));
            SetStatus(T("Manual entry failed.", "Ошибка ручного ввода."));
            _isLocked = false;
        }
        finally
        {
            SetBusy(false);
            _isProcessingFrame = false;
        }
    }

    private async void OnSyncNowClicked(object? sender, EventArgs e)
    {
        if (_isProcessingFrame)
        {
            return;
        }

        try
        {
            _isProcessingFrame = true;
            if (!await EnsureWifiSyncConfiguredAsync())
            {
                AutoSaveLabel.Text = T("SYNC NOT SET", "СИНХРОНИЗАЦИЯ НЕ НАСТРОЕНА");
                SetStatus(T("Desktop sync is not configured.", "Синхронизация с ПК не настроена."));
                return;
            }

            SetBusy(true);
            AutoSaveLabel.Text = T("SYNCING...", "СИНХРОНИЗАЦИЯ...");
            SetStatus(T("Sending pending phone readings...", "Отправляю ожидающие измерения..."));

            var sent = await _sync.TryDrainPendingAsync(_scanLoopCts?.Token ?? CancellationToken.None);
            var pending = _sync.CountPending();
            AutoSaveLabel.Text = pending > 0 ? string.Format(T("PENDING {0}", "ОЖИДАЕТ {0}"), pending) : T("SYNCED", "СИНХРОНИЗИРОВАНО");
            SetStatus(pending > 0
                ? string.Format(T("Sent {0}. {1} reading(s) still waiting on phone.", "Отправлено {0}. На телефоне ещё ожидает: {1}."), sent, pending)
                : string.Format(T("Sent {0}. Phone queue is empty.", "Отправлено {0}. Очередь телефона пуста."), sent));
        }
        catch (Exception ex)
        {
            AutoSaveLabel.Text = T("SYNC FAILED", "СИНХРОНИЗАЦИЯ НЕ УДАЛАСЬ");
            await DisplayAlertAsync(T("Sync failed", "Ошибка синхронизации"), ex.Message, T("OK", "ОК"));
            SetStatus(T("Manual sync failed.", "Ручная синхронизация не удалась."));
        }
        finally
        {
            SetBusy(false);
            _isProcessingFrame = false;
        }
    }

    private async void OnSysTapped(object? sender, TappedEventArgs e) =>
        await EditSingleValueAsync("SYS");

    private async void OnDiaTapped(object? sender, TappedEventArgs e) =>
        await EditSingleValueAsync("DIA");

    private async void OnPulseTapped(object? sender, TappedEventArgs e) =>
        await EditSingleValueAsync("PULSE");

    private async Task EditSingleValueAsync(string field)
    {
        if (_isProcessingFrame)
        {
            return;
        }

        if (_currentReading is null || _lastFrameImageData is null)
        {
            await DisplayAlertAsync(T("No reading yet", "Измерения ещё нет"), T("Aim at the display or tap Enter Values Manually first.", "Наведите на дисплей или нажмите Ввести вручную."), T("OK", "ОК"));
            return;
        }

        _isLocked = true;
        var initial = field switch
        {
            "SYS" => _currentReading.Systolic.ToString(),
            "DIA" => _currentReading.Diastolic.ToString(),
            _ => _currentReading.Pulse?.ToString()
        };
        var text = await DisplayPromptAsync(
            string.Format(T("Edit {0}", "Изменить {0}"), field),
            string.Format(T("Enter {0} value", "Введите значение {0}"), field),
            initialValue: initial,
            keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(text) || !int.TryParse(text, out var value))
        {
            SetStatus(T("Value edit cancelled.", "Правка значения отменена."));
            _isLocked = false;
            return;
        }

        _currentReading = field switch
        {
            "SYS" => _currentReading with { Systolic = value, Confidence = 1.0 },
            "DIA" => _currentReading with { Diastolic = value, Confidence = 1.0 },
            _ => _currentReading with { Pulse = value, Confidence = 1.0 }
        };
        UpdateReadingLabels(_currentReading);
        AutoSaveLabel.Text = T("CORRECTED", "ИСПРАВЛЕНО");
        SaveCorrectedButton.IsVisible = true;
        SetStatus(string.Format(T("{0} corrected. Tap another value or SAVE CORRECTED.", "{0} исправлено. Нажмите другое значение или СОХРАНИТЬ ИСПРАВЛЕННОЕ."), field));

        _isLocked = false;
    }

    private async void OnSaveCorrectedClicked(object? sender, EventArgs e)
    {
        if (_currentReading is null || _lastFrameImageData is null)
        {
            SetStatus(T("Nothing corrected to save.", "Нет исправленных данных для сохранения."));
            return;
        }

        if (_currentReading.Pulse is null)
        {
            SetStatus(T("Pulse is required. Tap PULSE and enter the value before saving.", "Пульс обязателен. Нажмите PULSE и введите значение перед сохранением."));
            return;
        }

        try
        {
            _isLocked = true;
            SetBusy(true);
            AutoSaveLabel.Text = T("SAVING CORRECTED...", "СОХРАНЯЮ ИСПРАВЛЕНИЯ...");
            await SaveManualReadingAsync(_currentReading, _lastFrameImageData, _scanLoopCts?.Token ?? CancellationToken.None);
            SaveCorrectedButton.IsVisible = false;
        }
        finally
        {
            SetBusy(false);
            _isLocked = false;
        }
    }

    private async void OnPhotoModeClicked(object? sender, EventArgs e)
    {
        if (Shell.Current is null)
        {
            return;
        }

        await Shell.Current.GoToAsync("//capture");
    }

    private async Task<bool> EnsureWifiSyncConfiguredAsync()
    {
        if (!string.IsNullOrWhiteSpace(MobileWifiSyncClient.GetEndpoint())
            && !string.IsNullOrWhiteSpace(MobileWifiSyncClient.GetSyncKey()))
        {
            return true;
        }

        var endpoint = await ResolveDesktopEndpointAsync();
        if (endpoint is null)
        {
            SetStatus(T("Desktop pairing cancelled.", "Сопряжение с ПК отменено."));
            return false;
        }

        endpoint = MobileWifiSyncClient.NormalizeEndpoint(endpoint);
        var key = await DisplayPromptAsync(
            T("Pairing PSK", "PSK сопряжения"),
            string.Format(T("Enter the one-time WPA2-PSK-style phrase shown on desktop for:\n{0}", "Введите одноразовую WPA2-PSK-подобную фразу с ПК для:\n{0}"), endpoint));
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var pairing = await new MobileWifiSyncClient().PairAsync(endpoint, key);
        if (!pairing.Accepted)
        {
            var retry = await DisplayActionSheetAsync(
                string.Format(T("Pairing failed: {0}", "Сопряжение не удалось: {0}"), pairing.Message),
                T("Pair later", "Подключить позже"),
                null,
                T("Retry found desktop", "Повторить поиск ПК"),
                T("Edit endpoint", "Изменить endpoint"));
            if (retry == T("Retry found desktop", "Повторить поиск ПК") || retry == T("Edit endpoint", "Изменить endpoint"))
            {
                return await EnsureWifiSyncConfiguredAsync();
            }

            SetStatus(T("Desktop pairing failed.", "Сопряжение с ПК не удалось."));
            return false;
        }

        if (string.IsNullOrWhiteSpace(pairing.SyncKey))
        {
            SetStatus(T("Desktop did not return a sync secret.", "ПК не вернул ключ синхронизации."));
            return false;
        }

        MobileWifiSyncClient.SaveSettings(endpoint, pairing.SyncKey);
        SetStatus(T("Desktop pairing confirmed.", "Сопряжение с ПК подтверждено."));
        return true;
    }

    private async Task<string?> ResolveDesktopEndpointAsync()
    {
        var discoveredEndpoint = await TryDiscoverDesktopEndpointAsync();
        if (discoveredEndpoint is not null)
        {
            return discoveredEndpoint;
        }

        while (true)
        {
            var action = await DisplayActionSheetAsync(
                T("Desktop was not found automatically", "ПК автоматически не найден"),
                T("Cancel", "Отмена"),
                null,
                T("Retry LAN discovery", "Повторить поиск в LAN"),
                T("Enter endpoint manually", "Ввести endpoint вручную"));
            if (action == T("Retry LAN discovery", "Повторить поиск в LAN"))
            {
                discoveredEndpoint = await TryDiscoverDesktopEndpointAsync();
                if (discoveredEndpoint is not null)
                {
                    return discoveredEndpoint;
                }
                continue;
            }

            if (action != T("Enter endpoint manually", "Ввести endpoint вручную"))
            {
                return null;
            }

            var endpoint = await DisplayPromptAsync(
                T("Desktop sync", "Синхронизация с ПК"),
                T("Enter desktop IP or endpoint. Examples:\n192.168.1.12\n192.168.1.12:53981\nhttp://192.168.1.12:53981/sync", "Введите IP ПК или endpoint. Примеры:\n192.168.1.12\n192.168.1.12:53981\nhttp://192.168.1.12:53981/sync"),
                initialValue: MobileWifiSyncClient.GetEndpoint(),
                keyboard: Keyboard.Url);
            if (MobileWifiSyncClient.TryNormalizeEndpoint(endpoint, out var normalized))
            {
                return normalized;
            }

            await DisplayAlertAsync(T("Bad endpoint", "Неверный endpoint"), T("Enter an IP like 192.168.1.12, or the full endpoint from desktop.", "Введите IP вроде 192.168.1.12 или полный endpoint с ПК."), T("OK", "ОК"));
        }
    }

    private async Task<string?> TryDiscoverDesktopEndpointAsync()
    {
        SetStatus(T("Searching for PrsMon Desktop on local network...", "Ищу PrsMon Desktop в локальной сети..."));
        var desktop = await new DesktopDiscoveryClient().DiscoverAsync();
        if (desktop is null)
        {
            SetStatus(T("Desktop not found automatically.", "ПК автоматически не найден."));
            return null;
        }

        var action = await DisplayActionSheetAsync(
            string.Format(T("Found {0}", "Найден {0}"), desktop.DeviceName),
            T("Cancel", "Отмена"),
            null,
            T("Pair with this desktop", "Подключиться к этому ПК"),
            T("Enter endpoint manually", "Ввести endpoint вручную"));
        if (action == T("Pair with this desktop", "Подключиться к этому ПК"))
        {
            return desktop.Endpoint;
        }

        return null;
    }

    private void StopScanLoop()
    {
        _scanLoopCts?.Cancel();
        _scanLoopCts?.Dispose();
        _scanLoopCts = null;

        try
        {
            CameraPreview.StopCameraPreview();
        }
        catch
        {
            // Preview may not have started yet.
        }
    }

    private async Task<byte[]> CaptureCurrentFrameAsync(CancellationToken token)
    {
        if (!await WaitForCameraHandlerAsync())
        {
            throw new InvalidOperationException("Camera is not ready for manual capture.");
        }

        await using var imageStream = await CameraPreview.CaptureImage(token);
        using var memory = new MemoryStream();
        await imageStream.CopyToAsync(memory, token);
        return memory.ToArray();
    }

    private async Task<PressureReading?> PromptManualValuesAsync(DateTimeOffset measuredAt)
    {
        var sysText = await DisplayPromptAsync(T("Systolic", "Систолическое"), T("Enter systolic (SYS)", "Введите верхнее давление (SYS)"), keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(sysText) || !int.TryParse(sysText, out var systolic))
        {
            return null;
        }

        var diaText = await DisplayPromptAsync(T("Diastolic", "Диастолическое"), T("Enter diastolic (DIA)", "Введите нижнее давление (DIA)"), keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(diaText) || !int.TryParse(diaText, out var diastolic))
        {
            return null;
        }

        var pulseText = await DisplayPromptAsync(T("Pulse", "Пульс"), T("Enter pulse (PULSE)", "Введите пульс (PULSE)"), keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(pulseText) || !int.TryParse(pulseText, out var pulse))
        {
            return null;
        }

        var reading = new PressureReading(
            systolic,
            diastolic,
            pulse,
            measuredAt,
            GetCurrentPeriod(),
            SourcePhotoId: null,
            Confidence: 1.0);

        if (PressureRangePolicy.IsPlausible(reading))
        {
            return reading;
        }

        var saveAnyway = await DisplayAlertAsync(
            T("Check values", "Проверьте значения"),
            string.Format(T("{0}/{1}, pulse {2} looks unusual. Save anyway?", "{0}/{1}, пульс {2} выглядят необычно. Сохранить?"), reading.Systolic, reading.Diastolic, reading.Pulse?.ToString() ?? T("n/a", "н/д")),
            T("Save", "Сохранить"),
            T("Edit", "Изменить"));

        return saveAnyway ? reading : await PromptManualValuesAsync(measuredAt);
    }

    private async Task SaveManualReadingAsync(PressureReading reading, byte[] imageData, CancellationToken token)
    {
        var tempPath = Path.Combine(FileSystem.CacheDirectory, $"manual_scan_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}.jpg");
        await File.WriteAllBytesAsync(tempPath, imageData, token);

        var savedReading = reading with { SourcePhotoId = Path.GetFileName(tempPath) };
        var syncResult = await _sync.SyncOrQueueAsync(savedReading, tempPath, token);
        if (syncResult.QueuedLocally)
        {
            await new PhotoArchiveService().SaveAsync(tempPath, savedReading, token);
        }

        _lastSavedReading = savedReading;
        _currentReading = savedReading;
        _lastSavedAt = DateTimeOffset.Now;
        TryVibrate();

        AutoSaveLabel.Text = syncResult.SentToDesktop ? T("MANUAL SYNCED", "РУЧНОЕ СИНХР.") : T("MANUAL QUEUED", "РУЧНОЕ В ОЧЕРЕДИ");
        SetStatus(syncResult.SentToDesktop
            ? string.Format(T("Manual reading sent: {0}/{1}, pulse {2}", "Ручное измерение отправлено: {0}/{1}, пульс {2}"), savedReading.Systolic, savedReading.Diastolic, savedReading.Pulse?.ToString() ?? T("n/a", "н/д"))
            : string.Format(T("Saved on phone, pending desktop sync: {0}/{1}, pulse {2}", "Сохранено на телефоне, ждёт синхронизации с ПК: {0}/{1}, пульс {2}"), savedReading.Systolic, savedReading.Diastolic, savedReading.Pulse?.ToString() ?? T("n/a", "н/д")));

        ResetStability();
        _isLocked = false;
    }

    private async Task<bool> WaitForCameraHandlerAsync()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (CameraPreview.Handler is not null)
            {
                return true;
            }

            SetStatus(string.Format(T("Waiting for camera view... {0}/20", "Жду камеру... {0}/20"), attempt + 1));
            await Task.Delay(150);
        }

        return false;
    }

    private void ResetStability()
    {
        _liveState.Clear();
    }

    private void ClearTransientReading()
    {
        _liveState.ObserveNoDisplay();
        if (_isLocked)
        {
            return;
        }

        _currentReading = null;
        SysLabel.Text = "---";
        DiaLabel.Text = "---";
        PulseLabel.Text = "---";
        SaveCorrectedButton.IsVisible = false;
        AutoSaveLabel.Text = T("AIM AT MONITOR", "НАВЕДИТЕ НА ТОНОМЕТР");
    }

    private async Task ResumeAfterAutoSaveAsync(CancellationToken token)
    {
        RescanButton.IsVisible = true;

        try
        {
            await Task.Delay(AutoResumeDelay, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        ResetStability();
        _isLocked = false;
        ClearTransientReading();
        RescanButton.IsVisible = false;
        SetStatus(T("Ready for the next reading.", "Готово к следующему измерению."));
    }

    private bool IsDuplicateOfLastSaved(PressureReading reading)
    {
        return _lastSavedReading is not null
            && DateTimeOffset.Now - _lastSavedAt < DuplicateReadingWindow
            && reading.Systolic == _lastSavedReading.Systolic
            && reading.Diastolic == _lastSavedReading.Diastolic
            && reading.Pulse == _lastSavedReading.Pulse;
    }

    private static void TryVibrate()
    {
        try
        {
            Vibration.Default.Vibrate(TimeSpan.FromMilliseconds(150));
        }
        catch
        {
            // Some devices disable vibration for sideloaded apps.
        }
    }

    private static async Task<bool> EnsureCameraPermissionAsync()
    {
        var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status == PermissionStatus.Granted)
        {
            return true;
        }

        status = await Permissions.RequestAsync<Permissions.Camera>();
        return status == PermissionStatus.Granted;
    }

    private void UpdateReadingLabels(PressureReading reading)
    {
        SysLabel.Text = reading.Systolic.ToString();
        DiaLabel.Text = reading.Diastolic.ToString();
        PulseLabel.Text = reading.Pulse?.ToString() ?? "---";
    }

    private static bool LooksLikeMonitorDisplay(byte[] imageData)
    {
#if ANDROID
        var options = new Android.Graphics.BitmapFactory.Options
        {
            InSampleSize = 8
        };
        using var bitmap = Android.Graphics.BitmapFactory.DecodeByteArray(imageData, 0, imageData.Length, options);
        if (bitmap is null || bitmap.Width < 20 || bitmap.Height < 20)
        {
            return false;
        }

        var left = bitmap.Width / 6;
        var right = bitmap.Width - left;
        var top = bitmap.Height / 4;
        var bottom = bitmap.Height * 3 / 4;
        var dark = 0;
        var bright = 0;
        var edges = 0;
        var samples = 0;

        for (var y = top + 1; y < bottom; y += 2)
        {
            for (var x = left + 1; x < right; x += 2)
            {
                var luminance = GetLuminance(bitmap.GetPixel(x, y));
                var leftLuminance = GetLuminance(bitmap.GetPixel(x - 1, y));
                var topLuminance = GetLuminance(bitmap.GetPixel(x, y - 1));
                if (luminance < 110)
                {
                    dark++;
                }
                else if (luminance > 155)
                {
                    bright++;
                }

                if (Math.Abs(luminance - leftLuminance) > 35 || Math.Abs(luminance - topLuminance) > 35)
                {
                    edges++;
                }

                samples++;
            }
        }

        if (samples == 0)
        {
            return false;
        }

        var darkRatio = dark / (double)samples;
        var brightRatio = bright / (double)samples;
        var edgeRatio = edges / (double)samples;
        return darkRatio is > 0.06 and < 0.78
            && brightRatio > 0.04
            && edgeRatio > 0.025;
#else
        return true;
#endif
    }

#if ANDROID
    private static int GetLuminance(int color)
    {
        return (int)(0.299 * Android.Graphics.Color.GetRedComponent(color)
            + 0.587 * Android.Graphics.Color.GetGreenComponent(color)
            + 0.114 * Android.Graphics.Color.GetBlueComponent(color));
    }
#endif

    private async Task<PressureReading?> PromptSingleValueEditAsync(PressureReading reading, string field)
    {
        var initial = field switch
        {
            "SYS" => reading.Systolic.ToString(),
            "DIA" => reading.Diastolic.ToString(),
            _ => reading.Pulse?.ToString() ?? string.Empty
        };

        var text = await DisplayPromptAsync(
            string.Format(T("Edit {0}", "Изменить {0}"), field),
            string.Format(T("Enter {0} value", "Введите значение {0}"), field),
            initialValue: initial,
            keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(text) || !int.TryParse(text.Trim(), out var value))
        {
            return null;
        }

        return field switch
        {
            "SYS" => reading with { Systolic = value, Confidence = 1.0 },
            "DIA" => reading with { Diastolic = value, Confidence = 1.0 },
            _ => reading with { Pulse = value, Confidence = 1.0 }
        };
    }

    private static MeasurementPeriod GetCurrentPeriod()
    {
        var hour = DateTime.Now.Hour;
        return hour is >= 5 and < 14 ? MeasurementPeriod.Morning : MeasurementPeriod.Evening;
    }

    private void SetBusy(bool isBusy)
    {
        BusyIndicator.IsRunning = isBusy;
        BusyIndicator.IsVisible = isBusy;
        RescanButton.IsEnabled = !isBusy;
        ManualEntryButton.IsEnabled = !isBusy;
        PhotoModeButton.IsEnabled = !isBusy;
        SyncNowButton.IsEnabled = !isBusy;
        SaveCorrectedButton.IsEnabled = !isBusy;
    }

    private void SetStatus(string text)
    {
        StatusLabel.Text = text;
    }

    private void ApplyLanguageText()
    {
        TitleLabel.Text = T("Live Scan", "Live-скан");
        SubtitleLabel.Text = T("Point at the monitor - stable values save automatically", "Наведите на тонометр - стабильные значения сохранятся автоматически");
        SysCaptionLabel.Text = T("SYS", "SYS");
        DiaCaptionLabel.Text = T("DIA", "DIA");
        PulseCaptionLabel.Text = T("PULSE", "ПУЛЬС");
        LiveModeButton.Text = T("LIVE SCAN", "LIVE-СКАН");
        PhotoModeButton.Text = T("PHOTO MODE", "ФОТО");
        RescanButton.Text = T("SCAN FRAME NOW", "СКАНИРОВАТЬ КАДР");
        ManualEntryButton.Text = T("ENTER VALUES MANUALLY", "ВВЕСТИ ВРУЧНУЮ");
        SaveCorrectedButton.Text = T("SAVE CORRECTED", "СОХРАНИТЬ ИСПРАВЛЕННОЕ");
        SyncNowButton.Text = T("SYNC NOW", "СИНХРОНИЗИРОВАТЬ");
        Title = T("Scan", "Скан");
    }

    private static string T(string english, string russian) =>
        AppLanguageService.Text(english, russian);

    private static string Shorten(string text)
    {
        var normalized = text.Replace(Environment.NewLine, " ", StringComparison.Ordinal).Trim();
        return normalized.Length <= 80 ? normalized : normalized[..80] + "...";
    }
}
