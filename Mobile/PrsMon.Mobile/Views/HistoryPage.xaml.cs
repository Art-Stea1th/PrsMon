using PrsMon.Core.Measurements;
using PrsMon.Core.Ocr;
using PrsMon.Infrastructure.Ocr;
using PrsMon.Infrastructure.Photos;
using PrsMon.Mobile.Services;

namespace PrsMon.Mobile.Views;

public partial class HistoryPage : ContentPage
{
    private readonly PhotoArchiveService _archive = new();
    private readonly SyncOutboxWriter _outbox = new();
    private readonly MobileMeasurementStore _store = new();

#if ANDROID
    private readonly IPhotoTextRecognizer _recognizer = new PluginMauiPhotoTextRecognizer();
#else
    private readonly IPhotoTextRecognizer _recognizer = null!;
#endif
    private readonly PressureOcrParser _parser = new();

    public HistoryPage()
    {
        InitializeComponent();
        ApplyLanguageText();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ApplyLanguageText();
        ReloadCaptures();
    }

    private void ReloadCaptures()
    {
        var captures = _archive.ListCaptures().ToList();
        var knownPhotoPaths = captures
            .Select(capture => Path.GetFullPath(capture.PhotoPath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var stored in _store.ListRecent())
        {
            if (!File.Exists(stored.PhotoPath) || !knownPhotoPaths.Add(Path.GetFullPath(stored.PhotoPath)))
            {
                continue;
            }

            captures.Add(new ArchivedCapture(
                stored.Id,
                stored.PhotoPath,
                stored.Reading.MeasuredAt,
                stored.Reading.Systolic,
                stored.Reading.Diastolic,
                stored.Reading.Pulse,
                stored.Reading.Confidence,
                GetSyncStatusText(stored.SyncStatus)));
        }

        var pendingCount = _store.CountPending();
        FolderLabel.Text = pendingCount > 0
            ? string.Format(T("{0}\n{1} reading(s) saved on phone, pending desktop sync", "{0}\nНа телефоне сохранено и ждёт синхронизации: {1}"), _archive.ArchiveDirectory, pendingCount)
            : string.Format(T("{0}\nAll local readings are synced or archived", "{0}\nВсе локальные измерения синхронизированы или архивированы"), _archive.ArchiveDirectory);

        CapturesList.ItemsSource = captures
            .OrderByDescending(capture => capture.CapturedAt)
            .ToArray();
    }

    private void OnRefreshing(object? sender, EventArgs e)
    {
        ReloadCaptures();
        RefreshHost.IsRefreshing = false;
    }

    private async void OnCaptureSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not ArchivedCapture capture)
        {
            return;
        }

        CapturesList.SelectedItem = null;

        var action = await DisplayActionSheetAsync(
            capture.Title,
            T("Cancel", "Отмена"),
            T("Delete", "Удалить"),
            T("Re-run OCR", "Повторить OCR"),
            T("Save to sync outbox", "Сохранить в очередь синхронизации"));

        switch (action)
        {
            case var rerun when rerun == T("Re-run OCR", "Повторить OCR"):
                await RerunOcrAsync(capture);
                break;
            case var save when save == T("Save to sync outbox", "Сохранить в очередь синхронизации"):
                await SaveToOutboxAsync(capture);
                break;
            case var delete when delete == T("Delete", "Удалить"):
                if (await DisplayAlertAsync(T("Delete capture?", "Удалить запись?"), T("This removes the photo from PrsMon history.", "Фото будет удалено из истории PrsMon."), T("Delete", "Удалить"), T("Cancel", "Отмена")))
                {
                    _archive.Delete(capture.Id);
                    ReloadCaptures();
                }
                break;
        }
    }

    private async Task RerunOcrAsync(ArchivedCapture capture)
    {
        try
        {
            var photo = new CapturedPhoto(
                Path.GetFileName(capture.PhotoPath),
                capture.PhotoPath,
                SyncOutboxWriter.ComputeSha256(capture.PhotoPath),
                capture.CapturedAt);

            var ocrResult = await _recognizer.RecognizeAsync(photo, CancellationToken.None);
            var parseResult = _parser.Parse(ocrResult, DateTimeOffset.Now, GetCurrentPeriod());

            if (parseResult.Reading is null)
            {
                await DisplayAlertAsync(T("OCR failed", "OCR не сработал"), parseResult.Warnings.FirstOrDefault() ?? T("No values found.", "Значения не найдены."), T("OK", "ОК"));
                return;
            }

            await DisplayAlertAsync(
                T("Recognized", "Распознано"),
                string.Format(T("{0}/{1}, pulse {2}", "{0}/{1}, пульс {2}"), parseResult.Reading.Systolic, parseResult.Reading.Diastolic, parseResult.Reading.Pulse?.ToString() ?? T("n/a", "н/д")),
                T("OK", "ОК"));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(T("OCR failed", "OCR не сработал"), ex.Message, T("OK", "ОК"));
        }
    }

    private async Task SaveToOutboxAsync(ArchivedCapture capture)
    {
        if (capture.Systolic is null || capture.Diastolic is null)
        {
            await DisplayAlertAsync(T("Missing values", "Нет значений"), T("Re-run OCR or capture again before syncing.", "Повторите OCR или снимите заново перед синхронизацией."), T("OK", "ОК"));
            return;
        }

        try
        {
            var reading = new PressureReading(
                capture.Systolic.Value,
                capture.Diastolic.Value,
                capture.Pulse,
                capture.CapturedAt,
                GetCurrentPeriod(),
                Path.GetFileName(capture.PhotoPath),
                capture.Confidence ?? 1.0);

            var outboxDir = await _outbox.SaveAsync(reading, capture.PhotoPath);
            await DisplayAlertAsync(T("Saved", "Сохранено"), string.Format(T("Reading copied to:\n{0}", "Измерение скопировано в:\n{0}"), outboxDir), T("OK", "ОК"));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync(T("Save failed", "Сохранение не удалось"), ex.Message, T("OK", "ОК"));
        }
    }

    private static MeasurementPeriod GetCurrentPeriod()
    {
        var hour = DateTime.Now.Hour;
        return hour is >= 5 and < 14 ? MeasurementPeriod.Morning : MeasurementPeriod.Evening;
    }

    private static string GetSyncStatusText(MobileSyncStatus status) =>
        status switch
        {
            MobileSyncStatus.Confirmed => T("Synced to desktop", "Синхронизировано с ПК"),
            MobileSyncStatus.Failed => T("Pending sync - last attempt failed", "Ожидает синхронизации - последняя попытка не удалась"),
            _ => T("Pending desktop sync", "Ожидает синхронизации с ПК")
        };

    private void ApplyLanguageText()
    {
        TitleLabel.Text = T("Capture History", "История снимков");
        SubtitleLabel.Text = T("Saved in app folder - not mixed with gallery", "Сохранено в папке приложения - не смешивается с галереей");
        CapturesList.EmptyView = new VerticalStackLayout
        {
            Padding = new Thickness(24),
            Spacing = 8,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label
                {
                    Text = T("No captures yet", "Снимков пока нет"),
                    HorizontalOptions = LayoutOptions.Center,
                    TextColor = (Color)Application.Current!.Resources["SecondaryTextColor"]
                },
                new Label
                {
                    Text = T("Use Live Scan or Capture Display", "Используйте Live-скан или Снять дисплей"),
                    HorizontalOptions = LayoutOptions.Center,
                    FontSize = 12,
                    TextColor = (Color)Application.Current!.Resources["DarkTextColor"]
                }
            }
        };
        Title = T("History", "История");
    }

    private static string T(string english, string russian) =>
        AppLanguageService.Text(english, russian);
}
