using PrsMon.Core.Measurements;
using PrsMon.Core.Ocr;
using PrsMon.Infrastructure.Ocr;
using PrsMon.Infrastructure.Photos;
using PrsMon.Mobile.Services;

namespace PrsMon.Mobile.Views;

public partial class CapturePage : ContentPage
{
    private readonly IPhotoTextRecognizer _recognizer;
    private readonly PressureOcrParser _parser = new();
    private readonly MobileSyncService _sync = new();
    private readonly PhotoArchiveService _archive = new();

    private string? _lastPhotoPath;
    private PressureReading? _lastReading;

    public CapturePage()
    {
#if ANDROID
        _recognizer = new PluginMauiPhotoTextRecognizer();
#else
        throw new PlatformNotSupportedException("PrsMon.Mobile currently supports Android only.");
#endif
        InitializeComponent();
        ApplyLanguageText();
        UpdateSyncButtonText();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ApplyLanguageText();
        UpdateSyncButtonText();
    }

    private async void OnCaptureClicked(object? sender, EventArgs e)
    {
        if (BusyIndicator.IsRunning)
        {
            return;
        }

        if (!await EnsureCameraPermissionAsync())
        {
            return;
        }

        SetBusy(true, "Opening camera...");

        try
        {
            var capture = await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions
            {
                Title = T("Capture blood pressure display", "Снять дисплей тонометра")
            });

            if (capture is null)
            {
                SetStatus(T("Capture cancelled.", "Съёмка отменена."));
                return;
            }

            SetStatus(T("Saving photo...", "Сохраняю фото..."));
            _lastPhotoPath = await SaveCapturedPhotoAsync(capture);
            ShowPreview(_lastPhotoPath);

            SetStatus(T("Recognizing numbers...", "Распознаю числа..."));
            var photoId = Path.GetFileName(_lastPhotoPath);
            var sha256 = SyncOutboxWriter.ComputeSha256(_lastPhotoPath);
            var capturedPhoto = new CapturedPhoto(photoId, _lastPhotoPath, sha256, DateTimeOffset.UtcNow);

            var ocrResult = await _recognizer.RecognizeAsync(capturedPhoto, CancellationToken.None);
            var measuredAt = DateTimeOffset.Now;
            var parseResult = _parser.Parse(ocrResult, measuredAt, GetCurrentPeriod());
            SetStatus(string.Format(T("OCR text: {0}", "OCR текст: {0}"), Shorten(ocrResult.FullText)));

            if (parseResult.Reading is null)
            {
                SetStatus(T("OCR failed. Enter values manually.", "OCR не сработал. Введите значения вручную."));
                var action = await DisplayActionSheetAsync(
                    string.IsNullOrWhiteSpace(ocrResult.FullText)
                        ? T("No values recognized.", "Значения не распознаны.")
                        : string.Format(T("OCR text:\n{0}", "OCR текст:\n{0}"), Shorten(ocrResult.FullText)),
                    T("Cancel", "Отмена"),
                    null,
                    T("Enter manually", "Ввести вручную"));
                if (action == T("Enter manually", "Ввести вручную"))
                {
                    await PromptManualValuesAsync(measuredAt);
                }
                return;
            }

            _lastReading = parseResult.Reading with { SourcePhotoId = photoId };

            UpdateReadingLabels(_lastReading);
            await ConfirmCapturedReadingAsync(measuredAt, parseResult.Warnings.FirstOrDefault(), ocrResult.FullText);
        }
        catch (FeatureNotSupportedException)
        {
            await DisplayAlertAsync(T("Camera unavailable", "Камера недоступна"), T("This device does not support camera capture.", "Это устройство не поддерживает съёмку камерой."), T("OK", "ОК"));
            SetStatus(T("Camera not supported.", "Камера не поддерживается."));
        }
        catch (PermissionException)
        {
            await DisplayAlertAsync(T("Permission required", "Нужно разрешение"), T("Camera permission is required to capture the monitor display.", "Для съёмки дисплея нужно разрешение камеры."), T("OK", "ОК"));
            SetStatus(T("Camera permission denied.", "Разрешение камеры отклонено."));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(T("Capture failed", "Съёмка не удалась"), ex.Message, T("OK", "ОК"));
            SetStatus(T("Capture failed.", "Съёмка не удалась."));
        }
        finally
        {
            SetBusy(false);
            UpdateSyncButtonText();
        }
    }

    private async void OnSyncClicked(object? sender, EventArgs e)
    {
        if (_lastReading is null || string.IsNullOrWhiteSpace(_lastPhotoPath))
        {
            if (!await EnsureWifiSyncConfiguredAsync())
            {
                SetStatus(T("Desktop sync is not configured.", "Синхронизация с ПК не настроена."));
                return;
            }

            var drained = await _sync.TryDrainPendingAsync();
            var pending = _sync.CountPending();
            await DisplayAlertAsync(
                T("Phone sync", "Синхронизация телефона"),
                pending > 0
                    ? string.Format(T("Phone has {0} reading(s) still waiting locally.\nSent to desktop now: {1}.", "На телефоне ещё ожидает {0} измерений.\nСейчас отправлено на ПК: {1}."), pending, drained)
                    : string.Format(T("Nothing to sync yet. Drained to desktop now: {0}.", "Пока нечего синхронизировать. Сейчас отправлено на ПК: {0}."), drained),
                T("OK", "ОК"));
            UpdateSyncButtonText();
            return;
        }

        try
        {
            if (!await EnsureWifiSyncConfiguredAsync())
            {
                SetStatus(T("Desktop sync is not configured.", "Синхронизация с ПК не настроена."));
                return;
            }

            SetBusy(true, T("Syncing with desktop...", "Синхронизирую с ПК..."));
            var outboxDir = await SaveToOutboxAsync();
            await DisplayAlertAsync(
                T("Sync", "Синхронизация"),
                outboxDir,
                T("OK", "ОК"));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(T("Sync failed", "Синхронизация не удалась"), ex.Message, T("OK", "ОК"));
            SetStatus(T("Sync failed.", "Синхронизация не удалась."));
        }
        finally
        {
            SetBusy(false);
            UpdateSyncButtonText();
        }
    }

    private async void OnManualEntryClicked(object? sender, EventArgs e)
    {
        if (BusyIndicator.IsRunning)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_lastPhotoPath))
        {
            await DisplayAlertAsync(T("Capture first", "Сначала фото"), T("Take a display photo first, then enter or edit the values.", "Сначала снимите дисплей, потом вводите или правьте значения."), T("OK", "ОК"));
            SetStatus(T("Capture a photo before manual entry.", "Снимите фото перед ручным вводом."));
            return;
        }

        try
        {
            SetBusy(true, T("Manual entry...", "Ручной ввод..."));
            await PromptManualValuesAsync(DateTimeOffset.Now, _lastReading);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(T("Manual entry failed", "Ручной ввод не удался"), ex.Message, T("OK", "ОК"));
            SetStatus(T("Manual entry failed.", "Ручной ввод не удался."));
        }
        finally
        {
            SetBusy(false);
            UpdateSyncButtonText();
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
        if (BusyIndicator.IsRunning)
        {
            return;
        }

        if (_lastReading is null || string.IsNullOrWhiteSpace(_lastPhotoPath))
        {
            await DisplayAlertAsync(T("No reading yet", "Измерения ещё нет"), T("Capture or enter a reading first, then tap SYS, DIA, or PULSE to correct it.", "Сначала снимите или введите измерение, затем нажмите SYS, DIA или PULSE для правки."), T("OK", "ОК"));
            return;
        }

        var initial = field switch
        {
            "SYS" => _lastReading.Systolic.ToString(),
            "DIA" => _lastReading.Diastolic.ToString(),
            _ => _lastReading.Pulse?.ToString()
        };
        var text = await DisplayPromptAsync(
            string.Format(T("Edit {0}", "Изменить {0}"), field),
            string.Format(T("Enter {0} value", "Введите значение {0}"), field),
            initialValue: initial,
            keyboard: Keyboard.Numeric);
        if (string.IsNullOrWhiteSpace(text) || !int.TryParse(text, out var value))
        {
            SetStatus(T("Value edit cancelled.", "Правка значения отменена."));
            return;
        }

        _lastReading = field switch
        {
            "SYS" => _lastReading with { Systolic = value, Confidence = 1.0 },
            "DIA" => _lastReading with { Diastolic = value, Confidence = 1.0 },
            _ => _lastReading with { Pulse = value, Confidence = 1.0 }
        };
        UpdateReadingLabels(_lastReading);
        SaveCorrectedButton.IsVisible = true;
        SetStatus(string.Format(T("{0} corrected. Tap another value or SAVE CORRECTED.", "{0} исправлено. Нажмите другое значение или СОХРАНИТЬ ИСПРАВЛЕННОЕ."), field));
    }

    private async void OnSaveCorrectedClicked(object? sender, EventArgs e)
    {
        if (_lastReading is null || string.IsNullOrWhiteSpace(_lastPhotoPath))
        {
            SetStatus(T("Nothing corrected to save.", "Нет исправленных данных для сохранения."));
            return;
        }

        if (_lastReading.Pulse is null)
        {
            SetStatus(T("Pulse is required. Tap PULSE and enter the value before saving.", "Пульс обязателен. Нажмите PULSE и введите значение перед сохранением."));
            return;
        }

        try
        {
            SetBusy(true, T("Saving corrected reading...", "Сохраняю исправленное измерение..."));
            await SaveToOutboxAsync();
            SaveCorrectedButton.IsVisible = false;
        }
        finally
        {
            SetBusy(false);
            UpdateSyncButtonText();
        }
    }

    private async void OnLiveModeClicked(object? sender, EventArgs e)
    {
        if (Shell.Current is null)
        {
            return;
        }

        await Shell.Current.GoToAsync("//scan");
    }

    private async Task<string> SaveToOutboxAsync()
    {
        if (_lastReading is null || string.IsNullOrWhiteSpace(_lastPhotoPath))
        {
            throw new InvalidOperationException("No reading to save.");
        }

        var syncResult = await _sync.SyncOrQueueAsync(_lastReading, _lastPhotoPath, CancellationToken.None);
        if (syncResult.QueuedLocally)
        {
            await _archive.SaveAsync(_lastPhotoPath, _lastReading, CancellationToken.None);
        }

        UpdateSyncButtonText();
        var status = syncResult.SentToDesktop
            ? string.Format(T("Sent to desktop. Pending drained first: {0}.", "Отправлено на ПК. Сначала выгружено из очереди: {0}."), syncResult.DrainedPending)
            : string.Format(T("Saved on phone, pending desktop sync.\n\n{0}", "Сохранено на телефоне, ждёт синхронизации с ПК.\n\n{0}"), syncResult.Message);
        SetStatus(status);
        return status;
    }

    private async Task ConfirmCapturedReadingAsync(DateTimeOffset measuredAt, string? warning, string ocrText)
    {
        if (_lastReading is null)
        {
            return;
        }

        var details = string.Format(
            T("{0}/{1}, pulse {2}", "{0}/{1}, пульс {2}"),
            _lastReading.Systolic,
            _lastReading.Diastolic,
            _lastReading.Pulse?.ToString() ?? T("missing", "не найден"));
        if (!string.IsNullOrWhiteSpace(warning))
        {
            details += $"\n{warning}";
        }

        var action = await DisplayActionSheetAsync(
            details,
            T("Cancel", "Отмена"),
            null,
            T("Save", "Сохранить"),
            T("Enter manually", "Ввести вручную"));

        if (action == T("Save", "Сохранить"))
        {
            if (_lastReading.Pulse is null)
            {
                SetStatus(T("Pulse is required before saving.", "Перед сохранением нужен пульс."));
                await PromptManualValuesAsync(measuredAt, _lastReading);
                return;
            }

            await SaveToOutboxAsync();
            return;
        }

        if (action == T("Enter manually", "Ввести вручную"))
        {
            await PromptManualValuesAsync(measuredAt, _lastReading);
            return;
        }

        SetStatus(T("Capture recognized but was not saved.", "Фото распознано, но не сохранено."));
        SaveCorrectedButton.IsVisible = true;
    }

    private async Task PromptManualValuesAsync(DateTimeOffset measuredAt, PressureReading? initialReading = null)
    {
        var sysText = await DisplayPromptAsync(
            T("Systolic", "Систолическое"),
            T("Enter systolic (SYS)", "Введите верхнее давление (SYS)"),
            keyboard: Keyboard.Numeric,
            initialValue: initialReading?.Systolic.ToString());
        if (string.IsNullOrWhiteSpace(sysText) || !int.TryParse(sysText, out var systolic))
        {
            SetStatus(T("Manual entry cancelled.", "Ручной ввод отменён."));
            return;
        }

        var diaText = await DisplayPromptAsync(
            T("Diastolic", "Диастолическое"),
            T("Enter diastolic (DIA)", "Введите нижнее давление (DIA)"),
            keyboard: Keyboard.Numeric,
            initialValue: initialReading?.Diastolic.ToString());
        if (string.IsNullOrWhiteSpace(diaText) || !int.TryParse(diaText, out var diastolic))
        {
            SetStatus(T("Manual entry cancelled.", "Ручной ввод отменён."));
            return;
        }

        var pulse = await PromptPulseAsync(initialReading?.Pulse);
        if (pulse is null)
        {
            return;
        }

        _lastReading = new PressureReading(
            systolic,
            diastolic,
            pulse,
            measuredAt,
            GetCurrentPeriod(),
            Path.GetFileName(_lastPhotoPath),
            1.0);

        UpdateReadingLabels(_lastReading);
        await SaveToOutboxAsync();
    }

    private async Task<int?> PromptPulseAsync(int? initialPulse)
    {
        var pulseText = await DisplayPromptAsync(
            T("Pulse", "Пульс"),
            T("Enter pulse (PULSE)", "Введите пульс (PULSE)"),
            keyboard: Keyboard.Numeric,
            initialValue: initialPulse?.ToString());
        if (string.IsNullOrWhiteSpace(pulseText) || !int.TryParse(pulseText, out var pulse))
        {
            SetStatus(T("Pulse entry cancelled.", "Ввод пульса отменён."));
            return null;
        }

        return pulse;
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

    private static async Task<string> SaveCapturedPhotoAsync(FileResult capture)
    {
        var archiveDir = Path.Combine(FileSystem.AppDataDirectory, "PrsMonCaptures");
        Directory.CreateDirectory(archiveDir);

        var fileName = $"capture_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}.jpg";
        var targetPath = Path.Combine(archiveDir, fileName);

        await using var source = await capture.OpenReadAsync();
        await using var target = File.Create(targetPath);
        await source.CopyToAsync(target);

        return targetPath;
    }

    private void ShowPreview(string photoPath)
    {
        PreviewImage.Source = ImageSource.FromFile(photoPath);
        PreviewImage.IsVisible = true;
        PreviewPlaceholder.IsVisible = false;
    }

    private void UpdateReadingLabels(PressureReading reading)
    {
        SysLabel.Text = reading.Systolic.ToString();
        DiaLabel.Text = reading.Diastolic.ToString();
        PulseLabel.Text = reading.Pulse?.ToString() ?? "---";
    }

    private void UpdateSyncButtonText()
    {
        var pending = _sync.CountPending();
        SyncButton.Text = pending > 0
            ? string.Format(T("SYNC READINGS ({0})", "СИНХРОНИЗИРОВАТЬ ({0})"), pending)
            : T("SYNC READINGS", "СИНХРОНИЗИРОВАТЬ");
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

        SetBusy(true, "Pairing with desktop...");
        try
        {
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
        finally
        {
            SetBusy(false);
        }
    }

    private async Task<string?> TryDiscoverDesktopEndpointAsync()
    {
        SetStatus(T("Searching for PrsMon Desktop on local network...", "Ищу PrsMon Desktop в локальной сети..."));
        var desktop = await new DesktopDiscoveryClient().DiscoverAsync();
        if (desktop is null)
        {
            SetStatus(T("Desktop not found automatically. Enter endpoint manually.", "ПК автоматически не найден. Введите endpoint вручную."));
            return null;
        }

        var useDiscovered = await DisplayAlertAsync(
            T("Desktop found", "ПК найден"),
            string.Format(T("Found {0}\n\n{1}\n\nUse this desktop?", "Найден {0}\n\n{1}\n\nИспользовать этот ПК?"), desktop.DeviceName, desktop.Endpoint),
            T("Use", "Использовать"),
            T("Manual", "Вручную"));
        if (!useDiscovered)
        {
            return null;
        }

        return desktop.Endpoint;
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

    private static MeasurementPeriod GetCurrentPeriod()
    {
        var hour = DateTime.Now.Hour;
        return hour is >= 5 and < 14 ? MeasurementPeriod.Morning : MeasurementPeriod.Evening;
    }

    private void SetBusy(bool isBusy, string? status = null)
    {
        BusyIndicator.IsRunning = isBusy;
        BusyIndicator.IsVisible = isBusy;
        CaptureButton.IsEnabled = !isBusy;
        ManualEntryButton.IsEnabled = !isBusy;
        SyncButton.IsEnabled = !isBusy;
        LiveModeButton.IsEnabled = !isBusy;
        SaveCorrectedButton.IsEnabled = !isBusy;

        if (!string.IsNullOrWhiteSpace(status))
        {
            SetStatus(status);
        }
    }

    private void SetStatus(string text)
    {
        StatusLabel.Text = text;
    }

    private void ApplyLanguageText()
    {
        TitleLabel.Text = T("PrsMon Companion", "PrsMon Companion");
        SubtitleLabel.Text = T("Capture display & Sync offline", "Фото дисплея и офлайн-синхронизация");
        PreviewTitleLabel.Text = T("[ Display Photo Preview ]", "[ Предпросмотр фото дисплея ]");
        PreviewSubtitleLabel.Text = T("No image captured yet", "Фото ещё не сделано");
        SysCaptionLabel.Text = T("SYS", "SYS");
        DiaCaptionLabel.Text = T("DIA", "DIA");
        PulseCaptionLabel.Text = T("PULSE", "ПУЛЬС");
        PhotoModeButton.Text = T("PHOTO MODE", "ФОТО");
        LiveModeButton.Text = T("LIVE SCAN", "LIVE-СКАН");
        CaptureButton.Text = T("CAPTURE DISPLAY", "СНЯТЬ ДИСПЛЕЙ");
        ManualEntryButton.Text = T("ENTER / EDIT VALUES", "ВВЕСТИ / ИЗМЕНИТЬ");
        SaveCorrectedButton.Text = T("SAVE CORRECTED", "СОХРАНИТЬ ИСПРАВЛЕННОЕ");
        Title = T("Capture", "Фото");
    }

    private static string T(string english, string russian) =>
        AppLanguageService.Text(english, russian);

    private static string Shorten(string text)
    {
        var normalized = text.Replace(Environment.NewLine, " ", StringComparison.Ordinal).Trim();
        return normalized.Length <= 60 ? normalized : normalized[..60] + "...";
    }
}
