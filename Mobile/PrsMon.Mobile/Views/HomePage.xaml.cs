using PrsMon.Core.Measurements;
using PrsMon.Mobile.Services;

namespace PrsMon.Mobile.Views;

public partial class HomePage : ContentPage
{
    private readonly MobileMeasurementStore _store = new();
    private readonly MobileSyncService _sync = new();
    private readonly TrendDrawable _trendDrawable = new();
    private bool _initializing;

    public HomePage()
    {
        InitializeComponent();
        TrendGraph.Drawable = _trendDrawable;
        LoadRanges();
        ApplyLanguageText();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ApplyLanguageText();
        ReloadDashboard();
    }

    private void LoadRanges()
    {
        _initializing = true;
        try
        {
            RangePicker.ItemsSource = new[]
            {
                T("Day", "День"),
                T("Week", "Неделя"),
                T("Month", "Месяц"),
                T("All time", "Всё время")
            };
            RangePicker.SelectedIndex = 1;
        }
        finally
        {
            _initializing = false;
        }
    }

    private void OnRangeChanged(object? sender, EventArgs e)
    {
        if (!_initializing)
        {
            ReloadDashboard();
        }
    }

    private async void OnLiveClicked(object? sender, EventArgs e) =>
        await Shell.Current.GoToAsync("//scan");

    private async void OnPhotoClicked(object? sender, EventArgs e) =>
        await Shell.Current.GoToAsync("//capture");

    private async void OnSyncClicked(object? sender, EventArgs e)
    {
        SyncButton.IsEnabled = false;
        try
        {
            var sent = await _sync.TryDrainPendingAsync();
            var pending = _sync.CountPending();
            await DisplayAlertAsync(
                T("Sync", "Синхронизация"),
                pending > 0
                    ? string.Format(T("Sent {0}. Pending on phone: {1}.", "Отправлено {0}. На телефоне ожидает: {1}."), sent, pending)
                    : string.Format(T("Sent {0}. Phone queue is empty.", "Отправлено {0}. Очередь телефона пуста."), sent),
                T("OK", "ОК"));
            ReloadDashboard();
        }
        finally
        {
            SyncButton.IsEnabled = true;
        }
    }

    private void ReloadDashboard()
    {
        var readings = _store.ListRecent()
            .Select(item => item.Reading)
            .Where(IsWithinSelectedRange)
            .OrderBy(reading => reading.MeasuredAt)
            .ToArray();

        _trendDrawable.SetReadings(readings);
        TrendGraph.Invalidate();

        SummaryLabel.Text = readings.Length == 0
            ? T("No measurements in this range.", "Нет измерений за выбранный период.")
            : string.Format(
                T("{0} reading(s). Latest: {1}/{2}, pulse {3}.", "{0} измерений. Последнее: {1}/{2}, пульс {3}."),
                readings.Length,
                readings[^1].Systolic,
                readings[^1].Diastolic,
                readings[^1].Pulse?.ToString() ?? T("n/a", "н/д"));
    }

    private bool IsWithinSelectedRange(PressureReading reading)
    {
        var localNow = DateTimeOffset.Now;
        var localMeasuredAt = reading.MeasuredAt.ToLocalTime();
        return RangePicker.SelectedIndex switch
        {
            0 => localMeasuredAt.Date == localNow.Date,
            1 => localMeasuredAt >= localNow.AddDays(-7),
            2 => localMeasuredAt >= localNow.AddMonths(-1),
            _ => true
        };
    }

    private void ApplyLanguageText()
    {
        TitleLabel.Text = T("PrsMon", "PrsMon");
        SubtitleLabel.Text = T("Measurements dashboard", "Панель измерений");
        ChartTitleLabel.Text = T("Pressure trend", "Тренд давления");
        LiveButton.Text = T("LIVE SCAN", "LIVE-СКАН");
        PhotoButton.Text = T("PHOTO", "ФОТО");
        SyncButton.Text = T("SYNC", "СИНХР.");
        Title = T("Home", "Главная");

        var selected = Math.Max(0, RangePicker.SelectedIndex);
        LoadRanges();
        RangePicker.SelectedIndex = selected;
    }

    private static string T(string english, string russian) =>
        AppLanguageService.Text(english, russian);
}

internal sealed class TrendDrawable : IDrawable
{
    private IReadOnlyList<PressureReading> _readings = Array.Empty<PressureReading>();

    public void SetReadings(IReadOnlyList<PressureReading> readings) =>
        _readings = readings;

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Color.FromArgb("#101012");
        canvas.FillRoundedRectangle(dirtyRect, 8);

        if (_readings.Count == 0)
        {
            canvas.FontColor = Color.FromArgb("#7F7F7F");
            canvas.FontSize = 14;
            canvas.DrawString("No data", dirtyRect, HorizontalAlignment.Center, VerticalAlignment.Center);
            return;
        }

        const float min = 40;
        const float max = 190;
        var plot = new RectF(
            dirtyRect.Left + 28,
            dirtyRect.Top + 18,
            Math.Max(1, dirtyRect.Width - 56),
            Math.Max(1, dirtyRect.Height - 48));

        canvas.StrokeColor = Color.FromArgb("#252528");
        canvas.StrokeSize = 1;
        for (var value = 60; value <= 180; value += 30)
        {
            var y = ToY(value, plot, min, max);
            canvas.DrawLine(plot.Left, y, plot.Right, y);
        }

        DrawSeries(canvas, plot, min, max, reading => reading.Systolic, Color.FromArgb("#FF3000"));
        DrawSeries(canvas, plot, min, max, reading => reading.Diastolic, Color.FromArgb("#4091FF"));
        DrawSeries(canvas, plot, min, max, reading => reading.Pulse ?? 0, Color.FromArgb("#CDFFB5"), skipZero: true);
    }

    private void DrawSeries(
        ICanvas canvas,
        RectF plot,
        float min,
        float max,
        Func<PressureReading, int> selector,
        Color color,
        bool skipZero = false)
    {
        var points = _readings
            .Select((reading, index) => new { reading, index, value = selector(reading) })
            .Where(item => !skipZero || item.value > 0)
            .ToArray();
        if (points.Length == 0)
        {
            return;
        }

        canvas.StrokeColor = color;
        canvas.StrokeSize = 3;
        PathF? path = null;
        foreach (var point in points)
        {
            var x = points.Length == 1
                ? plot.Center.X
                : plot.Left + (plot.Width * point.index / Math.Max(1, _readings.Count - 1));
            var y = ToY(point.value, plot, min, max);

            if (path is null)
            {
                path = new PathF();
                path.MoveTo(x, y);
            }
            else
            {
                path.LineTo(x, y);
            }

            canvas.FillColor = color;
            canvas.FillCircle(x, y, 3);
        }

        if (path is not null)
        {
            canvas.DrawPath(path);
        }
    }

    private static float ToY(float value, RectF plot, float min, float max)
    {
        var clamped = Math.Clamp(value, min, max);
        return plot.Bottom - ((clamped - min) / (max - min) * plot.Height);
    }
}
