using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PrsMon.Core.Measurements;
using PrsMon.Infrastructure.Storage;
using PrsMon.Infrastructure.Sync;

namespace PrsMon.Desktop;

public enum ChartRange
{
    Day,
    Week,
    Month,
    All
}

public partial class MainWindow : Window
{
    private readonly SqliteMeasurementRepository _repository;
    private readonly FileInboxWatcher _watcher;
    private readonly string _dbPath = @"D:\Projects\Programming\PrsMon\data\prsmon.db";
    private readonly string _photoArchiveDir = @"D:\Projects\Programming\PrsMon\photos";
    private readonly string _inboxDir = @"E:\Health\PrsMonCloud";
    private readonly string _trustedDevicesPath = @"D:\Projects\Programming\PrsMon\data\trusted-devices.txt";
    private const int WifiSyncPort = 53981;
    private const double ChartPlotLeft = 40;
    private const double ChartPlotRight = 18;
    private const double ChartPlotTop = 12;
    private const double ChartPlotBottom = 62;
    private const double ChartMinValue = 40;
    private const double ChartMaxValue = 180;
    private const double ChartLineHitWidth = 22;
    private const double ChartSelectedLineBottomInset = 24;

    private readonly List<PressureReading> _readings = new();
    private readonly Dictionary<string, string> _trustedDeviceTokens = new(StringComparer.Ordinal);
    private PressureReading? _selectedReading;
    private readonly DispatcherTimer _mobilePollTimer = new();
    private readonly WifiSyncReceiver _wifiReceiver;
    private readonly LanDiscoveryResponder _lanDiscovery;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _syncPromptOpen;
    private bool _syncImportRunning;
    private bool _mobilePullRunning;
    private bool _languageInitializing;
    private bool _themeInitializing;
    private bool _chartRangeInitializing;
    private string? _lastConnectedDevice;
    private readonly IReadOnlyList<IPAddress> _localSyncAddresses;
    private ChartRange _chartRange = ChartRange.Week;
    private string? _activePairingCode;
    private DateTimeOffset _activePairingCodeExpiresAt;
    private bool _allowClose;
    private double _chartHorizontalZoom = 1.0;
    private double _chartVerticalZoom = 1.0;
    private double _chartHorizontalOffset;
    private double _chartVerticalOffset;
    private bool _updatingChartScrollBars;
    private bool _isDraggingChartSelection;
    private DateTimeOffset? _hoveredChartReadingAt;

    public MainWindow()
    {
        InitializeComponent();
        DesktopLanguageService.ApplySavedLanguage();
        DesktopAccentService.ApplySavedTheme();
        InitializeLanguageSelector();
        InitializeThemeSelector();
        InitializeChartRangeSelector();
        ApplyLanguage();
        InitializeTrayIcon();

        // Initialize SQLite repository
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_dbPath)!);
        LoadTrustedDevices();
        _repository = new SqliteMeasurementRepository(_dbPath);
        _localSyncAddresses = LocalNetworkInterfaces.GetUsableIPv4Addresses();
        _wifiReceiver = new WifiSyncReceiver(
            _localSyncAddresses,
            WifiSyncPort,
            HandleWifiSyncRequestAsync,
            HandleWifiPairingAsync,
            HandleWifiStatusAsync);
        _lanDiscovery = new LanDiscoveryResponder(_localSyncAddresses, GetLocalSyncEndpoint);

        // Initialize file inbox watcher
        _watcher = new FileInboxWatcher(_inboxDir, _photoArchiveDir, _repository);
        _watcher.ReadingImported += OnReadingImported;
        _watcher.PendingReadingsDetected += OnPendingReadingsDetected;

        // Safely load database and start watcher after the constructor has completed
        Loaded += OnWindowLoaded;

        _mobilePollTimer.Interval = TimeSpan.FromSeconds(5);
        _mobilePollTimer.Tick += OnMobilePollTimerTick;
        StateChanged += OnWindowStateChanged;
        Closing += OnWindowClosing;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Set up DB schema and load initial records
            await _repository.InitializeAsync(CancellationToken.None);
            await RefreshHistoryListAsync();

            // Start watching for new sync files
            _watcher.Start();
            _wifiReceiver.Start();
            _lanDiscovery.Start();
            UpdateConnectivityDoctorStatus();
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(@"D:\Projects\Programming\PrsMon\error_log.txt", ex.ToString());
            }
            catch {}
            MessageBox.Show($"Failed to initialize database or watcher: {ex.Message}\n\nFull error logged to D:\\Projects\\Programming\\PrsMon\\error_log.txt", "Initialization Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void InitializeTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty)
                ?? System.Drawing.SystemIcons.Application,
            Text = "PrsMon Home Sync",
            Visible = true,
            ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip()
        };
        _trayIcon.ContextMenuStrip.Items.Add(T("Open PrsMon", "Открыть PrsMon"), null, (_, _) => RestoreFromTray());
        _trayIcon.ContextMenuStrip.Items.Add(T("Exit", "Выход"), null, (_, _) =>
        {
            _allowClose = true;
            Close();
        });
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            Hide();
            UpdateSyncStatus(T("PrsMon is running in the tray. Home sync stays active.", "PrsMon работает в трее. Домашняя синхронизация активна."));
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            _trayIcon?.Dispose();
            return;
        }

        e.Cancel = true;
        Hide();
        WindowState = WindowState.Minimized;
        UpdateSyncStatus(T("PrsMon is running in the tray. Use tray menu to exit.", "PrsMon работает в трее. Для выхода используйте меню в трее."));
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        UpdateSyncStatus();
    }

    private async Task RefreshHistoryListAsync()
    {
        _readings.Clear();

        // Load readings from the past year
        var now = DateTimeOffset.UtcNow;
        var pastYear = now.AddYears(-1);
        var loaded = await _repository.GetRangeAsync(pastYear, now.AddDays(1), CancellationToken.None);

        _readings.AddRange(loaded);

        PopulateHistoryPanel();
    }

    private void PopulateHistoryPanel()
    {
        HistoryContainer.Children.Clear();

        if (_readings.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = T(@"No measurements yet. Pair your phone over Wi-Fi or use USB Sync.", "Измерений пока нет. Подключите телефон по Wi-Fi или используйте USB Sync."),
                Foreground = (Brush)FindResource("TextDarkBrush"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(12, 40, 12, 12)
            };
            HistoryContainer.Children.Add(emptyText);
            RenderTrendChart();
            return;
        }

        foreach (var reading in _readings)
        {
            var itemBorder = CreateHistoryItemBorder(reading);
            HistoryContainer.Children.Add(itemBorder);
        }

        // Auto-select latest reading if nothing is selected
        if (_selectedReading == null && _readings.Count > 0)
        {
            SelectReading(_readings[0]);
        }

        RenderTrendChart();
    }

    private void OnTrendChartSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderTrendChart();
    }

    private void OnTrendChartMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var factor = e.Delta > 0 ? 1.12 : 1 / 1.12;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _chartVerticalZoom = Math.Clamp(_chartVerticalZoom * factor, 1.0, 3.0);
            _chartVerticalOffset = ClampViewportOffset(_chartVerticalOffset, _chartVerticalZoom);
        }
        else
        {
            _chartHorizontalZoom = Math.Clamp(_chartHorizontalZoom * factor, 1.0, 4.0);
            _chartHorizontalOffset = ClampViewportOffset(_chartHorizontalOffset, _chartHorizontalZoom);
        }

        e.Handled = true;
        RenderTrendChart();
    }

    private void OnTrendChartMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(TrendChartCanvas);
        if (TrySelectChartReadingAt(point, requireNearLine: true))
        {
            _isDraggingChartSelection = true;
            _hoveredChartReadingAt = null;
            TrendChartHost.CaptureMouse();
            RenderTrendChart();
            e.Handled = true;
        }
    }

    private void OnTrendChartMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingChartSelection)
        {
            UpdateChartHover(e.GetPosition(TrendChartCanvas));
            return;
        }

        var point = e.GetPosition(TrendChartCanvas);
        TrySelectChartReadingAt(point, requireNearLine: false);
        e.Handled = true;
    }

    private void OnTrendChartMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingChartSelection)
        {
            return;
        }

        _isDraggingChartSelection = false;
        TrendChartHost.ReleaseMouseCapture();
        var point = e.GetPosition(TrendChartCanvas);
        TrySelectChartReadingAt(point, requireNearLine: false);
        UpdateChartHover(point);
        e.Handled = true;
    }

    private void OnTrendChartMouseLeave(object sender, MouseEventArgs e)
    {
        if (_isDraggingChartSelection || _hoveredChartReadingAt is null)
        {
            return;
        }

        _hoveredChartReadingAt = null;
        RenderTrendChart();
    }

    private void UpdateChartHover(Point point)
    {
        var hovered = FindChartReadingAt(point, requireNearLine: true);
        var next = hovered?.MeasuredAt;
        if (_hoveredChartReadingAt == next)
        {
            return;
        }

        _hoveredChartReadingAt = next;
        RenderTrendChart();
    }

    private bool TrySelectChartReadingAt(Point point, bool requireNearLine)
    {
        var reading = FindChartReadingAt(point, requireNearLine);
        if (reading is null)
        {
            return false;
        }

        if (_selectedReading is not null && _selectedReading.MeasuredAt == reading.MeasuredAt)
        {
            return true;
        }

        SelectReading(reading);
        return true;
    }

    private PressureReading? FindChartReadingAt(Point point, bool requireNearLine)
    {
        var width = TrendChartCanvas.ActualWidth;
        var height = TrendChartCanvas.ActualHeight;
        if (width < 80 || height < 80)
        {
            return null;
        }

        var left = ChartPlotLeft;
        var top = ChartPlotTop;
        var plotWidth = Math.Max(1, width - ChartPlotLeft - ChartPlotRight);
        var plotHeight = Math.Max(1, height - ChartPlotTop - ChartPlotBottom);
        if (point.X < left || point.X > left + plotWidth || point.Y < top || point.Y > top + plotHeight)
        {
            return null;
        }

        var readings = GetVisibleChartReadings();
        if (readings.Length == 0)
        {
            return null;
        }

        var bestIndex = -1;
        var bestDistance = double.MaxValue;
        for (var index = 0; index < readings.Length; index++)
        {
            var x = ToX(index, readings.Length, left, plotWidth, _chartHorizontalZoom, _chartHorizontalOffset);
            var distance = Math.Abs(point.X - x);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestIndex = index;
            }
        }

        if (bestIndex < 0 || (requireNearLine && bestDistance > ChartLineHitWidth / 2))
        {
            return null;
        }

        return readings[bestIndex];
    }

    private void OnChartHorizontalScroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)
    {
        if (_updatingChartScrollBars)
        {
            return;
        }

        _chartHorizontalOffset = ClampViewportOffset(e.NewValue, _chartHorizontalZoom);
        RenderTrendChart();
    }

    private void OnChartVerticalScroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)
    {
        if (_updatingChartScrollBars)
        {
            return;
        }

        _chartVerticalOffset = ClampViewportOffset(e.NewValue, _chartVerticalZoom);
        RenderTrendChart();
    }

    private void RenderTrendChart()
    {
        TrendChartCanvas.Children.Clear();

        var width = TrendChartCanvas.ActualWidth;
        var height = TrendChartCanvas.ActualHeight;
        if (width < 80 || height < 80)
        {
            return;
        }

        var readings = GetVisibleChartReadings();
        if (readings.Length == 0)
        {
            AddChartText("No readings yet", width / 2 - 45, height / 2 - 10);
            return;
        }

        const double left = ChartPlotLeft;
        const double right = ChartPlotRight;
        const double top = ChartPlotTop;
        const double bottom = ChartPlotBottom;
        const double minValue = ChartMinValue;
        const double maxValue = ChartMaxValue;
        var plotWidth = Math.Max(1, width - left - right);
        var plotHeight = Math.Max(1, height - top - bottom);
        var plotClip = new RectangleGeometry(new Rect(left, top, plotWidth, plotHeight));
        _chartHorizontalOffset = ClampViewportOffset(_chartHorizontalOffset, _chartHorizontalZoom);
        _chartVerticalOffset = ClampViewportOffset(_chartVerticalOffset, _chartVerticalZoom);
        UpdateChartScrollBars();

        var verticalGridBrush = (Brush)FindResource("BorderBrush");
        var horizontalGridBrush = (Brush)FindResource("BorderLightBrush");
        var gridStep = _chartVerticalZoom >= 1.8 ? 10 : _chartVerticalZoom >= 1.2 ? 20 : 30;
        var (visibleMin, visibleMax) = GetZoomedRange(minValue, maxValue, _chartVerticalZoom, _chartVerticalOffset);
        var firstGridValue = (int)(Math.Ceiling(visibleMin / gridStep) * gridStep);
        for (var value = firstGridValue; value <= visibleMax; value += gridStep)
        {
            var y = ToY(value, top, plotHeight, minValue, maxValue, _chartVerticalZoom, _chartVerticalOffset);
            AddPlotChild(new Line
            {
                X1 = left,
                X2 = width - right,
                Y1 = y,
                Y2 = y,
                Stroke = horizontalGridBrush,
                Opacity = 0.72,
                StrokeThickness = 1
            }, plotClip);
            AddChartText(value.ToString(), 4, y - 8);
        }

        for (var index = 0; index < readings.Length; index++)
        {
            var readingAtIndex = readings[index];
            var x = ToX(index, readings.Length, left, plotWidth, _chartHorizontalZoom, _chartHorizontalOffset);
            var isSelectedTimestamp = _selectedReading is not null && _selectedReading.MeasuredAt == readingAtIndex.MeasuredAt;
            var isHoveredTimestamp = !_isDraggingChartSelection && _hoveredChartReadingAt == readingAtIndex.MeasuredAt;
            var selectionBrush = GetSelectionBrush();
            AddPlotChild(new Line
            {
                X1 = x,
                X2 = x,
                Y1 = top,
                Y2 = top + plotHeight,
                Stroke = verticalGridBrush,
                Opacity = 0.56,
                StrokeThickness = 1
            }, plotClip);

            if (isHoveredTimestamp)
            {
                AddVerticalLineGlow(x, top, plotHeight - ChartSelectedLineBottomInset, selectionBrush, plotClip);
            }

            if (isSelectedTimestamp)
            {
                AddPlotChild(new Line
                {
                    X1 = x,
                    X2 = x,
                    Y1 = top,
                    Y2 = top + plotHeight - ChartSelectedLineBottomInset,
                    Stroke = selectionBrush,
                    Opacity = _isDraggingChartSelection ? 1 : 0.88,
                    StrokeThickness = _isDraggingChartSelection ? 3 : 2
                }, plotClip);

            }

            var local = readingAtIndex.MeasuredAt.ToLocalTime();
            if (x >= left && x <= left + plotWidth)
            {
                var dateText = AddChartText(
                    local.ToString("dd.MM HH:mm"),
                    x - 28,
                    height - 46,
                    -35,
                    (isSelectedTimestamp || isHoveredTimestamp) ? selectionBrush : null,
                    (isSelectedTimestamp || isHoveredTimestamp) ? FontWeights.SemiBold : FontWeights.Normal);
                dateText.Cursor = Cursors.Hand;
                dateText.MouseLeftButtonDown += (_, _) => SelectReading(readingAtIndex);
            }
        }

        DrawSeries(
            readings,
            reading => reading.Systolic,
            T("SYS", "SYS"),
            "mmHg",
            Color.FromRgb(255, 48, 0),
            left,
            top,
            plotWidth,
            plotHeight,
            minValue,
            maxValue,
            readings,
            plotClip);
        DrawSeries(
            readings,
            reading => reading.Diastolic,
            T("DIA", "DIA"),
            "mmHg",
            Color.FromRgb(64, 145, 255),
            left,
            top,
            plotWidth,
            plotHeight,
            minValue,
            maxValue,
            readings,
            plotClip);
        DrawSeries(
            readings.Where(reading => reading.Pulse is not null).ToArray(),
            reading => reading.Pulse!.Value,
            T("PULSE", "PULSE"),
            "bpm",
            GetPulseSeriesColor(),
            left,
            top,
            plotWidth,
            plotHeight,
            minValue,
            maxValue,
            readings,
            plotClip);

        AddChartSelectionHitLayer(readings, left, top, plotWidth, plotHeight, plotClip);
        AddChartText(string.Format(T("Wheel: width, Ctrl+wheel: height", "Колесо: ширина, Ctrl+колесо: высота")), left, height - 14);
    }

    private void AddChartSelectionHitLayer(
        IReadOnlyList<PressureReading> readings,
        double left,
        double top,
        double plotWidth,
        double plotHeight,
        Geometry plotClip)
    {
        if (readings.Count == 0)
        {
            return;
        }

        for (var index = 0; index < readings.Count; index++)
        {
            var reading = readings[index];
            var x = ToX(index, readings.Count, left, plotWidth, _chartHorizontalZoom, _chartHorizontalOffset);
            const double width = ChartLineHitWidth;

            var hitArea = new Rectangle
            {
                Width = width,
                Height = plotHeight,
                Fill = Brushes.Transparent,
                Cursor = Cursors.SizeWE,
                Tag = reading
            };
            hitArea.MouseLeftButtonDown += (_, e) =>
            {
                SelectReading(reading);
                _isDraggingChartSelection = true;
                TrendChartHost.CaptureMouse();
                RenderTrendChart();
                e.Handled = true;
            };
            Canvas.SetLeft(hitArea, x - width / 2);
            Canvas.SetTop(hitArea, top);
            AddPlotChild(hitArea, plotClip);
        }
    }

    private PressureReading[] GetVisibleChartReadings() =>
        _readings
            .Where(IsInSelectedChartRange)
            .OrderBy(reading => reading.MeasuredAt)
            .ToArray();

    private void AddVerticalLineGlow(double x, double top, double height, Brush selectionBrush, Geometry plotClip)
    {
        if (selectionBrush is not SolidColorBrush solidBrush)
        {
            return;
        }

        var color = solidBrush.Color;
        var transparent = System.Windows.Media.Color.FromArgb(0, color.R, color.G, color.B);
        var visible = System.Windows.Media.Color.FromArgb(150, color.R, color.G, color.B);

        var leftGlow = new Rectangle
        {
            Width = 3,
            Height = height,
            Fill = new LinearGradientBrush(transparent, visible, new Point(0, 0), new Point(1, 0))
        };
        Canvas.SetLeft(leftGlow, x - 3);
        Canvas.SetTop(leftGlow, top);
        AddPlotChild(leftGlow, plotClip);

        var rightGlow = new Rectangle
        {
            Width = 3,
            Height = height,
            Fill = new LinearGradientBrush(visible, transparent, new Point(0, 0), new Point(1, 0))
        };
        Canvas.SetLeft(rightGlow, x);
        Canvas.SetTop(rightGlow, top);
        AddPlotChild(rightGlow, plotClip);
    }

    private void DrawSeries(
        IReadOnlyList<PressureReading> readings,
        Func<PressureReading, int> selector,
        string seriesName,
        string unit,
        System.Windows.Media.Color color,
        double left,
        double top,
        double plotWidth,
        double plotHeight,
        double minValue,
        double maxValue,
        IReadOnlyList<PressureReading> allReadings,
        Geometry plotClip)
    {
        if (readings.Count == 0)
        {
            return;
        }

        var points = new PointCollection();
        for (var index = 0; index < readings.Count; index++)
        {
            var xIndex = FindReadingIndex(allReadings, readings[index]);
            var x = ToX(xIndex, allReadings.Count, left, plotWidth, _chartHorizontalZoom, _chartHorizontalOffset);
            var y = ToY(selector(readings[index]), top, plotHeight, minValue, maxValue, _chartVerticalZoom, _chartVerticalOffset);
            points.Add(new Point(x, y));
        }

        AddPlotChild(new Polyline
        {
            Points = points,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2
        }, plotClip);

        for (var index = 0; index < points.Count - 1; index++)
        {
            var start = points[index];
            var end = points[index + 1];
            var startReading = readings[index];
            var endReading = readings[index + 1];
            var segmentTooltip = BuildChartSegmentTooltip(
                seriesName,
                unit,
                selector(startReading),
                selector(endReading),
                startReading,
                endReading);

            var segmentHitArea = new Line
            {
                X1 = start.X,
                Y1 = start.Y,
                X2 = end.X,
                Y2 = end.Y,
                Stroke = Brushes.Transparent,
                StrokeThickness = 14,
                ToolTip = segmentTooltip,
                Cursor = Cursors.Hand,
                Tag = startReading
            };
            segmentHitArea.MouseLeftButtonDown += (_, _) => SelectReading(startReading);
            ApplyFastTooltip(segmentHitArea);
            AddPlotChild(segmentHitArea, plotClip);
        }

        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            var reading = readings[index];
            var value = selector(reading);
            var tooltip = BuildChartPointTooltip(seriesName, unit, value, reading);

            var hitArea = new Ellipse
            {
                Width = 18,
                Height = 18,
                Fill = Brushes.Transparent,
                ToolTip = tooltip,
                Cursor = Cursors.Hand,
                Tag = reading
            };
            hitArea.MouseLeftButtonDown += (_, _) => SelectReading(reading);
            ApplyFastTooltip(hitArea);
            Canvas.SetLeft(hitArea, point.X - 9);
            Canvas.SetTop(hitArea, point.Y - 9);
            AddPlotChild(hitArea, plotClip);

            var isSelected = _selectedReading is not null && _selectedReading.MeasuredAt == reading.MeasuredAt;
            if (isSelected)
            {
                var selectedRing = new Ellipse
                {
                    Width = 13,
                    Height = 13,
                    Stroke = new SolidColorBrush(color),
                    StrokeThickness = 2,
                    Fill = Brushes.Transparent
                };
                Canvas.SetLeft(selectedRing, point.X - 6.5);
                Canvas.SetTop(selectedRing, point.Y - 6.5);
                AddPlotChild(selectedRing, plotClip);
            }

            var dot = new Ellipse
            {
                Width = isSelected ? 7 : 5,
                Height = isSelected ? 7 : 5,
                Fill = new SolidColorBrush(color),
                ToolTip = tooltip,
                Cursor = Cursors.Hand,
                Tag = reading
            };
            dot.MouseLeftButtonDown += (_, _) => SelectReading(reading);
            ApplyFastTooltip(dot);
            Canvas.SetLeft(dot, point.X - (isSelected ? 3.5 : 2.5));
            Canvas.SetTop(dot, point.Y - (isSelected ? 3.5 : 2.5));
            AddPlotChild(dot, plotClip);
        }
    }

    private void AddPlotChild(UIElement element, Geometry plotClip)
    {
        element.Clip = plotClip;
        TrendChartCanvas.Children.Add(element);
    }

    private static int FindReadingIndex(IReadOnlyList<PressureReading> allReadings, PressureReading reading)
    {
        for (var index = 0; index < allReadings.Count; index++)
        {
            if (ReferenceEquals(allReadings[index], reading) || allReadings[index].MeasuredAt == reading.MeasuredAt)
            {
                return index;
            }
        }

        return 0;
    }

    private static void ApplyFastTooltip(DependencyObject element)
    {
        ToolTipService.SetInitialShowDelay(element, 250);
        ToolTipService.SetBetweenShowDelay(element, 50);
        ToolTipService.SetShowDuration(element, 6500);
    }

    private bool IsInSelectedChartRange(PressureReading reading)
    {
        var localNow = DateTimeOffset.Now;
        var localMeasuredAt = reading.MeasuredAt.ToLocalTime();
        return _chartRange switch
        {
            ChartRange.Day => localMeasuredAt.Date == localNow.Date,
            ChartRange.Week => localMeasuredAt >= localNow.AddDays(-7),
            ChartRange.Month => localMeasuredAt >= localNow.AddMonths(-1),
            _ => true
        };
    }

    private ToolTip BuildChartPointTooltip(string seriesName, string unit, int value, PressureReading reading)
    {
        var category = ClassifySeriesValue(seriesName, value);
        return CreateChartTooltip(
            string.Format(T("{0}: {1} {2}", "{0}: {1} {2}"), seriesName, value, unit),
            [
                string.Format(T("Measured: {0:f}", "Измерено: {0:f}"), reading.MeasuredAt.ToLocalTime()),
                string.Format(T("Full reading: {0}/{1}, pulse {2}", "Полное измерение: {0}/{1}, пульс {2}"), reading.Systolic, reading.Diastolic, reading.Pulse?.ToString() ?? T("n/a", "н/д"))
            ],
            category.Title,
            category.Description,
            GetAssessmentBrush(seriesName, value));
    }

    private ToolTip BuildChartSegmentTooltip(
        string seriesName,
        string unit,
        int startValue,
        int endValue,
        PressureReading startReading,
        PressureReading endReading)
    {
        var average = (int)Math.Round((startValue + endValue) / 2.0);
        var category = ClassifySeriesValue(seriesName, average);
        var delta = endValue - startValue;
        var direction = delta > 0
            ? T("rising", "рост")
            : delta < 0
                ? T("falling", "снижение")
                : T("stable", "стабильно");

        var statusBrush = delta < 0
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(85, 190, 255))
            : GetAssessmentBrush(seriesName, average);
        return CreateChartTooltip(
            string.Format(T("{0} segment: {1} -> {2} {3}", "Участок {0}: {1} -> {2} {3}"), seriesName, startValue, endValue, unit),
            [
                string.Format(T("Direction: {0}, delta {1:+#;-#;0}", "Динамика: {0}, дельта {1:+#;-#;0}"), direction, delta),
                string.Format(T("From: {0:g}", "От: {0:g}"), startReading.MeasuredAt.ToLocalTime()),
                string.Format(T("To: {0:g}", "До: {0:g}"), endReading.MeasuredAt.ToLocalTime()),
                string.Format(T("Segment average: {0} {1}", "Среднее участка: {0} {1}"), average, unit)
            ],
            delta < 0 ? T("Values are moving down", "Параметры идут вниз") : category.Title,
            delta < 0 ? T("Downward movement is highlighted separately; interpret it with the absolute value and symptoms.", "Снижение выделено отдельно; оценивайте его вместе с абсолютным значением и самочувствием.") : category.Description,
            statusBrush);
    }

    private ToolTip CreateChartTooltip(
        string title,
        IReadOnlyList<string> facts,
        string status,
        string description,
        Brush statusBrush)
    {
        var root = new StackPanel
        {
            MinWidth = 260,
            MaxWidth = 360
        };
        root.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = (Brush)FindResource("TextLightBrush"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });

        foreach (var fact in facts)
        {
            root.Children.Add(new TextBlock
            {
                Text = fact,
                Foreground = (Brush)FindResource("TextBrush"),
                Margin = new Thickness(0, 0, 0, 3)
            });
        }

        var statusBlock = new Border
        {
            BorderBrush = (Brush)FindResource("BorderLightBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 8, 0, 0),
            Background = (Brush)FindResource("ControlDarkBrush")
        };
        var statusStack = new StackPanel();
        statusStack.Children.Add(new TextBlock
        {
            Text = status,
            Foreground = statusBrush,
            FontWeight = FontWeights.SemiBold
        });
        statusStack.Children.Add(new TextBlock
        {
            Text = description,
            Foreground = (Brush)FindResource("TextDarkBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        });
        statusBlock.Child = statusStack;
        root.Children.Add(statusBlock);

        return new ToolTip { Content = root };
    }

    private static Brush GetAssessmentBrush(string seriesName, int value)
    {
        if (seriesName.Contains("PULSE", StringComparison.OrdinalIgnoreCase))
        {
            return value switch
            {
                < 55 => new SolidColorBrush(System.Windows.Media.Color.FromRgb(85, 190, 255)),
                < 90 => new SolidColorBrush(System.Windows.Media.Color.FromRgb(205, 255, 181)),
                < 120 => new SolidColorBrush(System.Windows.Media.Color.FromRgb(236, 205, 90)),
                _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 82, 54))
            };
        }

        return value switch
        {
            < 95 => new SolidColorBrush(System.Windows.Media.Color.FromRgb(85, 190, 255)),
            < 130 => new SolidColorBrush(System.Windows.Media.Color.FromRgb(205, 255, 181)),
            < 140 => new SolidColorBrush(System.Windows.Media.Color.FromRgb(236, 205, 90)),
            _ => new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 82, 54))
        };
    }

    private static ValueAssessment ClassifySeriesValue(string seriesName, int value)
    {
        if (seriesName.Contains("DIA", StringComparison.OrdinalIgnoreCase))
        {
            return value switch
            {
                < 40 => new(T("Critically low diastolic range", "Критически низкий диапазон диастолического давления"), T("This is below the usual physiological range and warrants urgent attention if real.", "Это ниже обычного физиологического диапазона и требует срочного внимания, если значение реальное.")),
                < 50 => new(T("Markedly low diastolic range", "Выраженно низкий диапазон диастолического давления"), T("May indicate hypotension or measurement error; recheck and consider symptoms.", "Может указывать на гипотонию или ошибку измерения; перепроверьте и учитывайте симптомы.")),
                < 60 => new(T("Low diastolic range", "Низкий диапазон диастолического давления"), T("Often acceptable in some people, but should be interpreted with symptoms and trend.", "У некоторых людей допустимо, но важно учитывать симптомы и динамику.")),
                < 70 => new(T("Optimal diastolic range", "Оптимальный диапазон диастолического давления"), T("Generally a favorable resting diastolic value.", "Обычно благоприятное значение нижнего давления в покое.")),
                < 80 => new(T("Normal diastolic range", "Нормальный диапазон диастолического давления"), T("Within the usual target range for many adults.", "В пределах обычного целевого диапазона для многих взрослых.")),
                < 85 => new(T("High-normal diastolic range", "Высоко-нормальный диапазон диастолического давления"), T("Still below hypertension threshold, but worth monitoring as part of the trend.", "Ещё ниже порога гипертензии, но стоит отслеживать в динамике.")),
                < 90 => new(T("Elevated diastolic range", "Повышенный диапазон диастолического давления"), T("Borderline elevation; repeated values matter more than one point.", "Пограничное повышение; важнее повторяемость, чем одна точка.")),
                < 100 => new(T("Stage 1 hypertensive diastolic range", "Диастолический диапазон гипертензии 1 степени"), T("Repeated readings in this range should be discussed with a clinician.", "Повторяющиеся значения в этом диапазоне стоит обсудить с врачом.")),
                < 110 => new(T("Stage 2 hypertensive diastolic range", "Диастолический диапазон гипертензии 2 степени"), T("A clearly high range if confirmed by repeated measurements.", "Явно высокий диапазон, если подтверждается повторными измерениями.")),
                _ => new(T("Hypertensive crisis diastolic range", "Кризовый диапазон диастолического давления"), T("Very high if real; follow medical guidance urgently, especially with symptoms.", "Очень высокое значение, если оно реально; при симптомах нужна срочная медицинская помощь."))
            };
        }

        if (seriesName.Contains("PULSE", StringComparison.OrdinalIgnoreCase))
        {
            return value switch
            {
                < 35 => new(T("Critically low heart-rate range", "Критически низкий диапазон пульса"), T("Below the usual resting range; urgent attention is appropriate if real or symptomatic.", "Ниже обычного диапазона покоя; при реальности значения или симптомах нужна срочная оценка.")),
                < 45 => new(T("Marked bradycardia range", "Выраженная брадикардия"), T("Can be normal in trained athletes, but otherwise should be interpreted carefully.", "Может быть нормой у тренированных людей, но в других случаях требует осторожной оценки.")),
                < 55 => new(T("Low resting heart-rate range", "Низкий диапазон пульса в покое"), T("Slightly low; trend and symptoms are important.", "Немного ниже обычного; важны динамика и симптомы.")),
                < 65 => new(T("Excellent resting heart-rate range", "Очень хороший диапазон пульса в покое"), T("Often considered a favorable resting pulse for many adults.", "Часто считается благоприятным пульсом в покое для многих взрослых.")),
                < 80 => new(T("Good resting heart-rate range", "Хороший диапазон пульса в покое"), T("A common comfortable resting pulse range.", "Распространённый комфортный диапазон пульса в покое.")),
                < 90 => new(T("Normal resting heart-rate range", "Нормальный диапазон пульса в покое"), T("Within the broad expected adult resting range.", "В пределах широкого ожидаемого диапазона пульса в покое.")),
                < 100 => new(T("High-normal heart-rate range", "Высоко-нормальный диапазон пульса"), T("Still near the upper end of resting range; monitor context and trend.", "Ближе к верхней границе покоя; важны контекст и динамика.")),
                < 120 => new(T("Elevated heart-rate range", "Повышенный диапазон пульса"), T("May reflect stress, activity, illness, medication, or measurement context.", "Может отражать стресс, нагрузку, болезнь, лекарства или контекст измерения.")),
                < 140 => new(T("Very high heart-rate range", "Очень высокий диапазон пульса"), T("High for resting measurements; recheck at rest and consider symptoms.", "Высоко для измерения в покое; перепроверьте в покое и учитывайте симптомы.")),
                _ => new(T("Critical tachycardia range", "Критически высокий диапазон пульса"), T("Very high if resting and real; urgent guidance is appropriate with symptoms.", "Очень высоко, если это покой и значение реально; при симптомах нужна срочная помощь."))
            };
        }

        return value switch
        {
            < 70 => new(T("Critically low systolic range", "Критически низкий диапазон систолического давления"), T("Below the usual physiological range and warrants urgent attention if real.", "Ниже обычного физиологического диапазона и требует срочного внимания, если значение реальное.")),
            < 85 => new(T("Markedly low systolic range", "Выраженно низкий диапазон систолического давления"), T("May indicate hypotension or measurement error; recheck and consider symptoms.", "Может указывать на гипотонию или ошибку измерения; перепроверьте и учитывайте симптомы.")),
            < 95 => new(T("Low systolic range", "Низкий диапазон систолического давления"), T("Can be acceptable for some people, but symptoms and trend matter.", "У некоторых людей допустимо, но важны симптомы и динамика.")),
            < 110 => new(T("Optimal systolic range", "Оптимальный диапазон систолического давления"), T("Generally a favorable resting systolic value.", "Обычно благоприятное верхнее давление в покое.")),
            < 120 => new(T("Normal systolic range", "Нормальный диапазон систолического давления"), T("Within the usual target range for many adults.", "В пределах обычного целевого диапазона для многих взрослых.")),
            < 130 => new(T("High-normal systolic range", "Высоко-нормальный диапазон систолического давления"), T("Below hypertension threshold, but worth watching over time.", "Ниже порога гипертензии, но стоит отслеживать в динамике.")),
            < 140 => new(T("Elevated systolic range", "Повышенный диапазон систолического давления"), T("Borderline elevation; repeated readings matter more than a single point.", "Пограничное повышение; важнее повторяемость, чем одна точка.")),
            < 160 => new(T("Stage 1 hypertensive systolic range", "Систолический диапазон гипертензии 1 степени"), T("Repeated values in this range should be discussed with a clinician.", "Повторяющиеся значения в этом диапазоне стоит обсудить с врачом.")),
            < 180 => new(T("Stage 2 hypertensive systolic range", "Систолический диапазон гипертензии 2 степени"), T("A clearly high range if confirmed by repeated measurements.", "Явно высокий диапазон, если подтверждается повторными измерениями.")),
            _ => new(T("Hypertensive crisis systolic range", "Кризовый диапазон систолического давления"), T("Very high if real; follow medical guidance urgently, especially with symptoms.", "Очень высокое значение, если оно реально; при симптомах нужна срочная медицинская помощь."))
        };
    }

    private sealed record ValueAssessment(string Title, string Description);

    private static double ToX(int index, int count, double left, double plotWidth, double zoom, double offset)
    {
        if (count <= 1)
        {
            return left + plotWidth / 2;
        }

        var visibleFraction = GetVisibleFraction(zoom);
        var normalized = (double)index / (count - 1);
        return left + ((normalized - offset) / visibleFraction) * plotWidth;
    }

    private static (double Min, double Max) GetZoomedRange(double minValue, double maxValue, double zoom, double offset)
    {
        var visibleFraction = GetVisibleFraction(zoom);
        var range = maxValue - minValue;
        var visibleMin = minValue + range * offset;
        return (visibleMin, visibleMin + range * visibleFraction);
    }

    private static double ToY(double value, double top, double plotHeight, double minValue, double maxValue, double zoom, double offset)
    {
        var (zoomedMin, zoomedMax) = GetZoomedRange(minValue, maxValue, zoom, offset);
        var clamped = Math.Min(zoomedMax, Math.Max(zoomedMin, value));
        return top + (zoomedMax - clamped) / (zoomedMax - zoomedMin) * plotHeight;
    }

    private static double GetVisibleFraction(double zoom) => 1 / Math.Max(1, zoom);

    private static double ClampViewportOffset(double offset, double zoom)
    {
        var maxOffset = Math.Max(0, 1 - GetVisibleFraction(zoom));
        return Math.Clamp(offset, 0, maxOffset);
    }

    private void UpdateChartScrollBars()
    {
        _updatingChartScrollBars = true;
        try
        {
            UpdateChartScrollBar(ChartHorizontalScrollBar, _chartHorizontalZoom, _chartHorizontalOffset);
            UpdateChartScrollBar(ChartVerticalScrollBar, _chartVerticalZoom, _chartVerticalOffset);
        }
        finally
        {
            _updatingChartScrollBars = false;
        }
    }

    private static void UpdateChartScrollBar(System.Windows.Controls.Primitives.ScrollBar scrollBar, double zoom, double offset)
    {
        var visibleFraction = GetVisibleFraction(zoom);
        var maxOffset = Math.Max(0, 1 - visibleFraction);
        scrollBar.Maximum = maxOffset;
        scrollBar.ViewportSize = visibleFraction;
        scrollBar.LargeChange = Math.Max(0.05, visibleFraction * 0.7);
        scrollBar.SmallChange = Math.Max(0.01, visibleFraction * 0.15);
        scrollBar.IsEnabled = maxOffset > 0.001;
        scrollBar.Opacity = scrollBar.IsEnabled ? 1 : 0.35;
        scrollBar.Value = Math.Clamp(offset, 0, maxOffset);
    }

    private System.Windows.Media.Color GetPulseSeriesColor()
    {
        return DesktopAccentService.IsEffectiveLightTheme
            ? System.Windows.Media.Color.FromRgb(46, 125, 50)
            : System.Windows.Media.Color.FromRgb(205, 255, 181);
    }

    private Brush GetSelectionBrush()
    {
        var color = DesktopAccentService.IsEffectiveLightTheme
            ? System.Windows.Media.Color.FromRgb(218, 145, 0)
            : System.Windows.Media.Color.FromRgb(214, 168, 79);
        return new SolidColorBrush(color);
    }

    private TextBlock AddChartText(string text, double left, double top, double angle = 0, Brush? foreground = null, FontWeight? fontWeight = null)
    {
        var textBlock = new TextBlock
        {
            Text = text,
            Foreground = foreground ?? (Brush)FindResource("TextDarkBrush"),
            FontSize = 10,
            FontWeight = fontWeight ?? FontWeights.Normal
        };
        if (Math.Abs(angle) > 0.1)
        {
            textBlock.RenderTransform = new RotateTransform(angle);
        }
        Canvas.SetLeft(textBlock, left);
        Canvas.SetTop(textBlock, top);
        TrendChartCanvas.Children.Add(textBlock);
        return textBlock;
    }

    private Border CreateHistoryItemBorder(PressureReading reading)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("ControlDarkBrush"),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            Tag = reading
        };

        border.MouseLeftButtonDown += (s, e) =>
        {
            if (s is Border b && b.Tag is PressureReading r)
            {
                SelectReading(r);
            }
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left color tag depending on blood pressure values
        var statusColor = GetPressureStatusColor(reading);
        var tagRect = new Rectangle
        {
            Width = 4,
            Height = 32,
            Fill = new SolidColorBrush(statusColor),
            Margin = new Thickness(0, 0, 10, 0)
        };
        Grid.SetColumn(tagRect, 0);
        grid.Children.Add(tagRect);

        // Center values and metadata
        var textStack = new StackPanel();
        var valuesText = new TextBlock
        {
            Text = $"{reading.Systolic} / {reading.Diastolic}",
            Foreground = (Brush)FindResource("TextLightBrush"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold
        };
        var metaText = new TextBlock
        {
            Text = $"{reading.MeasuredAt.LocalTime():g} • {T("Pulse", "Пульс")} {reading.Pulse?.ToString() ?? "---"}",
            Foreground = (Brush)FindResource("TextDarkBrush"),
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0)
        };
        textStack.Children.Add(valuesText);
        textStack.Children.Add(metaText);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        // Right AM/PM period tag
        var periodBorder = new Border
        {
            Background = (Brush)FindResource("ControlBrush"),
            Padding = new Thickness(6, 3, 6, 3),
            VerticalAlignment = VerticalAlignment.Center
        };
        var periodText = new TextBlock
        {
            Text = reading.Period == MeasurementPeriod.Morning ? "AM" : "PM",
            Foreground = (Brush)FindResource("TextBrush"),
            FontSize = 10,
            FontWeight = FontWeights.Bold
        };
        periodBorder.Child = periodText;
        Grid.SetColumn(periodBorder, 2);
        grid.Children.Add(periodBorder);

        border.Child = grid;

        // Visual selection indicator matching WPF details view style
        if (_selectedReading != null && _selectedReading.MeasuredAt == reading.MeasuredAt)
        {
            border.Background = (Brush)FindResource("ControlLightBrush");
            border.BorderBrush = (Brush)FindResource("BorderBrush");
        }

        return border;
    }

    private void SelectReading(PressureReading reading)
    {
        _selectedReading = reading;

        // Update details panel
        DetailSystolic.Text = $"{reading.Systolic} mmHg";
        DetailDiastolic.Text = $"{reading.Diastolic} mmHg";
        DetailPulse.Text = reading.Pulse.HasValue ? $"{reading.Pulse} bpm" : "--- bpm";
        DetailTimestamp.Text = $"{reading.MeasuredAt.ToLocalTime():f} ({LocalizePeriod(reading.Period)})";
        UpdateSeriesLegendColors();

        // Update hover photo preview.
        PhotoInfoIcon.ToolTip = T("No photo", "Фото отсутствует");
        PhotoContainer.Children.Clear();
        if (!string.IsNullOrWhiteSpace(reading.SourcePhotoId))
        {
            var photoPath = System.IO.Path.Combine(_photoArchiveDir, reading.SourcePhotoId);
            if (File.Exists(photoPath))
            {
                try
                {
                    var imageSource = new System.Windows.Media.Imaging.BitmapImage();
                    imageSource.BeginInit();
                    imageSource.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    imageSource.UriSource = new Uri(photoPath);
                    imageSource.EndInit();

                    var imageControl = new Image
                    {
                        Source = imageSource,
                        Stretch = Stretch.Uniform
                    };
                    PhotoContainer.Children.Add(imageControl);
                    PhotoInfoIcon.ToolTip = new Image
                    {
                        Source = imageSource,
                        Stretch = Stretch.Uniform,
                        Width = 260,
                        Height = 260
                    };
                }
                catch
                {
                    ShowPhotoPlaceholderText(T("[ Photo Corrupted or Missing ]", "[ Фото повреждено или отсутствует ]"));
                    PhotoInfoIcon.ToolTip = T("Photo corrupted or missing", "Фото повреждено или отсутствует");
                }
            }
            else
            {
                ShowPhotoPlaceholderText(T("[ Photo File Lost ]", "[ Файл фото потерян ]"));
                PhotoInfoIcon.ToolTip = T("Photo file lost", "Файл фото потерян");
            }
        }
        else
        {
            ShowPhotoPlaceholderText(T("[ No Photo Available ]", "[ Фото отсутствует ]"));
        }

        // Refresh borders to show selection highlight
        foreach (UIElement child in HistoryContainer.Children)
        {
            if (child is Border border && border.Tag is PressureReading r)
            {
                var isSelected = r.MeasuredAt == reading.MeasuredAt;
                border.BorderBrush = (Brush)FindResource("BorderBrush");
                border.Background = isSelected
                    ? (Brush)FindResource("ControlLightBrush")
                    : (Brush)FindResource("ControlDarkBrush");
            }
        }

        Dispatcher.BeginInvoke(() => ScrollHistoryToReading(reading), DispatcherPriority.Background);
        EnsureChartSelectionVisible(reading);
        RenderTrendChart();
    }

    private void ScrollHistoryToReading(PressureReading reading)
    {
        for (var index = 0; index < HistoryContainer.Children.Count; index++)
        {
            if (HistoryContainer.Children[index] is Border border && border.Tag is PressureReading r && r.MeasuredAt == reading.MeasuredAt)
            {
                var itemCenter = border.TranslatePoint(new Point(border.ActualWidth / 2, border.ActualHeight / 2), HistoryContainer);
                var targetOffset = Math.Max(0, itemCenter.Y - HistoryScrollViewer.ViewportHeight / 2);
                HistoryScrollViewer.ScrollToVerticalOffset(targetOffset);
                return;
            }
        }
    }

    private void EnsureChartSelectionVisible(PressureReading reading)
    {
        var chartReadings = _readings
            .Where(IsInSelectedChartRange)
            .OrderBy(item => item.MeasuredAt)
            .ToArray();
        var index = -1;
        for (var i = 0; i < chartReadings.Length; i++)
        {
            if (chartReadings[i].MeasuredAt == reading.MeasuredAt)
            {
                index = i;
                break;
            }
        }
        if (chartReadings.Length > 1 && index >= 0)
        {
            var normalizedX = (double)index / (chartReadings.Length - 1);
            var visibleX = GetVisibleFraction(_chartHorizontalZoom);
            if (normalizedX < _chartHorizontalOffset || normalizedX > _chartHorizontalOffset + visibleX)
            {
                _chartHorizontalOffset = ClampViewportOffset(normalizedX - visibleX / 2, _chartHorizontalZoom);
            }
        }

        var normalizedY = Math.Clamp((reading.Systolic - 40) / 140.0, 0, 1);
        var visibleY = GetVisibleFraction(_chartVerticalZoom);
        if (normalizedY < _chartVerticalOffset || normalizedY > _chartVerticalOffset + visibleY)
        {
            _chartVerticalOffset = ClampViewportOffset(normalizedY - visibleY / 2, _chartVerticalZoom);
        }
    }

    private void ShowPhotoPlaceholderText(string text)
    {
        var placeholder = new TextBlock
        {
            Text = text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("TextDarkBrush")
        };
        PhotoContainer.Children.Add(placeholder);
    }

    private static System.Windows.Media.Color GetPressureStatusColor(PressureReading reading)
    {
        // Pure domain-inspired coloring for visual status
        if (reading.Systolic >= 140 || reading.Diastolic >= 90)
        {
            return System.Windows.Media.Color.FromRgb(255, 48, 0); // ScarletRed (Crisis / High)
        }
        if (reading.Systolic >= 130 || reading.Diastolic >= 85)
        {
            return System.Windows.Media.Color.FromRgb(231, 134, 35); // ZestOrange (Pre-elevated)
        }
        return System.Windows.Media.Color.FromRgb(205, 255, 181); // ReefGreen (Normal)
    }

    private async void OnReadingImported(object? sender, ReadingImportedEventArgs e)
    {
        // This is safely marshalled to the UI thread because of the SynchronizationContext used by FileInboxWatcher
        await RefreshHistoryListAsync();

        // Automatically select the newly imported reading
        SelectReading(e.Reading);
    }

    private async void OnPendingReadingsDetected(object? sender, PendingReadingsDetectedEventArgs e)
    {
        await PromptAndImportPendingAsync(e.Count);
    }

    private void InitializeLanguageSelector()
    {
        _languageInitializing = true;
        try
        {
            LanguageComboBox.ItemsSource = DesktopLanguageService.SupportedLanguages
                .Select(language => language.DisplayName)
                .ToArray();
            var current = DesktopLanguageService.CurrentLanguage;
            LanguageComboBox.SelectedIndex = DesktopLanguageService.SupportedLanguages
                .Select((language, index) => new { language.Code, index })
                .First(item => item.Code == current.Code)
                .index;
        }
        finally
        {
            _languageInitializing = false;
        }
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_languageInitializing || LanguageComboBox.SelectedIndex < 0)
        {
            return;
        }

        var selected = DesktopLanguageService.SupportedLanguages[LanguageComboBox.SelectedIndex];
        DesktopLanguageService.SaveLanguage(selected.Code);
        ApplyLanguage();
        PopulateHistoryPanel();
        if (_selectedReading is not null)
        {
            SelectReading(_selectedReading);
        }
        UpdateSyncStatus();
    }

    private void InitializeThemeSelector()
    {
        _themeInitializing = true;
        try
        {
            ThemeComboBox.ItemsSource = DesktopAccentService.ThemeOptions
                .Select(option => T(option.EnglishName, option.RussianName))
                .ToArray();
            var current = DesktopAccentService.CurrentTheme;
            ThemeComboBox.SelectedIndex = DesktopAccentService.ThemeOptions
                .Select((option, index) => new { option.Code, index })
                .First(item => item.Code == current.Code)
                .index;
        }
        finally
        {
            _themeInitializing = false;
        }
    }

    private void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_themeInitializing || ThemeComboBox.SelectedIndex < 0)
        {
            return;
        }

        var selected = DesktopAccentService.ThemeOptions[ThemeComboBox.SelectedIndex];
        DesktopAccentService.SaveTheme(selected.Code);
        UpdateSeriesLegendColors();
        PopulateHistoryPanel();
        RenderTrendChart();
        if (_selectedReading is not null)
        {
            SelectReading(_selectedReading);
        }
    }

    private void InitializeChartRangeSelector()
    {
        _chartRangeInitializing = true;
        try
        {
            ChartRangeComboBox.ItemsSource = new[]
            {
                T("Day", "День"),
                T("Week", "Неделя"),
                T("Month", "Месяц"),
                T("All", "Всё")
            };
            ChartRangeComboBox.SelectedIndex = (int)_chartRange;
        }
        finally
        {
            _chartRangeInitializing = false;
        }
    }

    private void OnChartRangeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_chartRangeInitializing || ChartRangeComboBox.SelectedIndex < 0)
        {
            return;
        }

        _chartRange = (ChartRange)ChartRangeComboBox.SelectedIndex;
        RenderTrendChart();
    }

    private void ApplyLanguage()
    {
        Title = T("PrsMon - Personal Pressure Monitor", "PrsMon - личный монитор давления");
        HistoryTitleText.Text = T("History Log", "История");
        HistorySubtitleText.Text = T("Morning and evening measurements", "Утренние и вечерние измерения");
        SyncStatusTitleText.Text = T("Sync Status", "Статус синхронизации");
        DashboardTitleText.Text = T("PrsMon Dashboard", "Панель PrsMon");
        DashboardSubtitleText.Text = T("Personal pressure trends and daily metrics", "Личные тренды давления и дневные показатели");
        InitializeThemeSelector();
        ThemeComboBox.ToolTip = T("Theme", "Тема");
        InitializeChartRangeSelector();
        PairPhoneButton.Content = T("Pair Phone", "Подключить телефон");
        UsbSyncButton.Content = T("USB Sync", "USB Sync");
        ChartTitleText.Text = T("Blood Pressure Trend", "Тренд давления");
        UpdateSeriesLegendColors();
        SysLegendText.ToolTip = T("SYS: systolic pressure, upper blood pressure value.", "SYS: систолическое давление, верхнее значение.");
        DiaLegendText.ToolTip = T("DIA: diastolic pressure, lower blood pressure value.", "DIA: диастолическое давление, нижнее значение.");
        PulseLegendText.ToolTip = T("PULSE: heart rate in beats per minute.", "PULSE: пульс, ударов в минуту.");
        var sysTip = T("SYS: systolic pressure, upper blood pressure value.", "SYS: систолическое давление, верхнее значение.");
        var diaTip = T("DIA: diastolic pressure, lower blood pressure value.", "DIA: диастолическое давление, нижнее значение.");
        var pulseTip = T("PULSE: heart rate in beats per minute.", "PULSE: пульс, ударов в минуту.");
        var timeTip = T("Measurement timestamp and period.", "Время измерения и период.");
        SystolicIconText.ToolTip = SystolicTitleText.ToolTip = DetailSystolic.ToolTip = sysTip;
        DiastolicIconText.ToolTip = DiastolicTitleText.ToolTip = DetailDiastolic.ToolTip = diaTip;
        PulseIconText.ToolTip = PulseTitleText.ToolTip = DetailPulse.ToolTip = pulseTip;
        TimestampIconText.ToolTip = TimestampTitleText.ToolTip = DetailTimestamp.ToolTip = timeTip;
        SourceImageTitleText.Text = T("Source Image", "Исходное фото");
        DetailsTitleText.Text = T("Measurement Details", "Детали измерения");
        PhotoInfoIcon.ToolTip = T("No photo", "Фото отсутствует");
        SystolicTitleText.Text = T("Systolic", "Систолическое");
        DiastolicTitleText.Text = T("Diastolic", "Диастолическое");
        PulseTitleText.Text = T("Pulse", "Пульс");
        TimestampTitleText.Text = T("Timestamp", "Время");
        EditValuesButton.Content = T("Edit Values", "Изменить значения");
        ConfirmRecordButton.Content = T("Confirm Record", "Подтвердить запись");
        ExportXmlButton.Content = T("Export XML", "Экспорт XML");
        ExportPdfButton.Content = T("Export PDF", "Экспорт PDF");
        FooterText.Text = T("PrsMon Local Instance", "Локальный экземпляр PrsMon");
    }

    private void UpdateSeriesLegendColors()
    {
        var sysBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 48, 0));
        var diaBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(64, 145, 255));
        var pulseBrush = new SolidColorBrush(GetPulseSeriesColor());
        var timeBrush = GetSelectionBrush();
        SysLegendText.Foreground = sysBrush;
        DiaLegendText.Foreground = diaBrush;
        PulseLegendText.Foreground = pulseBrush;
        SystolicIconText.Foreground = DetailSystolic.Foreground = sysBrush;
        DiastolicIconText.Foreground = DetailDiastolic.Foreground = diaBrush;
        PulseIconText.Foreground = DetailPulse.Foreground = pulseBrush;
        TimestampIconText.Foreground = timeBrush;
    }

    private void OnPairPhoneClicked(object sender, RoutedEventArgs e)
    {
        var endpoint = GetLocalSyncEndpoint();
        _activePairingCode = GeneratePairingPsk();
        _activePairingCodeExpiresAt = DateTimeOffset.Now.AddMinutes(5);
        var message =
            string.Format(T("Desktop is waiting for PrsMon Mobile on the local network.\n\nEndpoint:\n{0}\n\nOne-time WPA2-PSK-style pairing phrase:\n{1}\n\nThe phrase expires in 5 minutes. After approval, the phone receives a private per-device sync token automatically.", "ПК ждёт PrsMon Mobile в локальной сети.\n\nEndpoint:\n{0}\n\nОдноразовая WPA2-PSK-подобная фраза сопряжения:\n{1}\n\nФраза действует 5 минут. После подтверждения телефон получит приватный токен синхронизации для этого устройства автоматически."), endpoint, _activePairingCode);

        try
        {
            Clipboard.SetText($"Endpoint: {endpoint}{Environment.NewLine}Pairing PSK: {_activePairingCode}");
        }
        catch
        {
            // Clipboard access can fail on locked desktops; the dialog still shows the values.
        }

        UpdateSyncStatus(T("Waiting for phone pairing over Wi-Fi...", "Жду сопряжение телефона по Wi-Fi..."), isPending: true);
        MessageBox.Show(message, T("Pair Phone", "Подключить телефон"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void OnManualSyncClicked(object sender, RoutedEventArgs e)
    {
        await PullFromConnectedMobileAndPromptAsync(showNoDeviceMessage: true);

        var pending = _watcher.CountPendingReadings();
        if (pending <= 0)
        {
            UpdateSyncStatus(T("No mobile readings waiting.", "Нет ожидающих измерений с телефона."));
            MessageBox.Show(
                string.Format(T("No mobile readings found in:\n{0}", "Измерения телефона не найдены в:\n{0}"), _inboxDir),
                T("Mobile Sync", "Синхронизация телефона"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await PromptAndImportPendingAsync(pending);
    }

    private void OnExportXmlClicked(object sender, RoutedEventArgs e)
    {
        var readings = GetExportReadings();
        if (readings.Count == 0)
        {
            MessageBox.Show(T("No readings in the selected range.", "Нет измерений в выбранном диапазоне."), T("Export", "Экспорт"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = T("Export XML", "Экспорт XML"),
            Filter = "XML (*.xml)|*.xml",
            FileName = $"prsmon-{DateTime.Now:yyyyMMdd-HHmm}.xml"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var document = new XDocument(
            new XElement("prsmon",
                new XAttribute("exportedAt", DateTimeOffset.Now.ToString("O")),
                new XAttribute("range", _chartRange.ToString()),
                new XElement("summary", BuildRecommendationText(readings)),
                new XElement("readings",
                    readings.Select(reading =>
                        new XElement("reading",
                            new XAttribute("measuredAt", reading.MeasuredAt.ToString("O")),
                            new XAttribute("period", reading.Period),
                            new XElement("systolic", reading.Systolic),
                            new XElement("diastolic", reading.Diastolic),
                            new XElement("pulse", reading.Pulse),
                            new XElement("confidence", reading.Confidence),
                            new XElement("sourcePhotoId", reading.SourcePhotoId))))));
        document.Save(dialog.FileName);
        UpdateSyncStatus(string.Format(T("Exported XML: {0}", "XML выгружен: {0}"), dialog.FileName));
    }

    private async void OnEditValuesClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedReading is null)
        {
            MessageBox.Show(T("Select a measurement first.", "Сначала выберите измерение."), T("Edit Values", "Изменить значения"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var edited = ShowEditReadingDialog(_selectedReading);
        if (edited is null)
        {
            return;
        }

        await _repository.SaveAsync(edited, CancellationToken.None);
        await RefreshHistoryListAsync();
        SelectReading(edited);
        UpdateSyncStatus(T("Measurement values updated.", "Значения измерения обновлены."));
    }

    private async void OnConfirmRecordClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedReading is null)
        {
            MessageBox.Show(T("Select a measurement first.", "Сначала выберите измерение."), T("Confirm Record", "Подтвердить запись"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirmed = _selectedReading with { Confidence = 1.0 };
        await _repository.SaveAsync(confirmed, CancellationToken.None);
        await RefreshHistoryListAsync();
        SelectReading(confirmed);
        UpdateSyncStatus(T("Measurement confirmed.", "Измерение подтверждено."));
    }

    private void OnExportPdfClicked(object sender, RoutedEventArgs e)
    {
        var readings = GetExportReadings();
        if (readings.Count == 0)
        {
            MessageBox.Show(T("No readings in the selected range.", "Нет измерений в выбранном диапазоне."), T("Export", "Экспорт"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = T("Export PDF", "Экспорт PDF"),
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = $"prsmon-report-{DateTime.Now:yyyyMMdd-HHmm}.pdf"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        WriteSimplePdf(dialog.FileName, BuildPdfReportLines(readings));
        UpdateSyncStatus(string.Format(T("Exported PDF: {0}", "PDF выгружен: {0}"), dialog.FileName));
    }

    private IReadOnlyList<PressureReading> GetExportReadings() =>
        _readings
            .Where(IsInSelectedChartRange)
            .OrderBy(reading => reading.MeasuredAt)
            .ToArray();

    private PressureReading? ShowEditReadingDialog(PressureReading reading)
    {
        var dialog = new Window
        {
            Title = T("Edit Measurement Values", "Изменить значения измерения"),
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            Background = (Brush)FindResource("WindowBackgroundBrush"),
            Foreground = (Brush)FindResource("TextBrush"),
            ShowInTaskbar = false
        };

        var root = new StackPanel
        {
            Margin = new Thickness(18),
            MinWidth = 360
        };

        root.Children.Add(new TextBlock
        {
            Text = T("Edit selected measurement", "Правка выбранного измерения"),
            Foreground = (Brush)FindResource("TextLightBrush"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });

        root.Children.Add(new TextBlock
        {
            Text = $"{reading.MeasuredAt.ToLocalTime():f} · {reading.Systolic}/{reading.Diastolic}, {T("pulse", "пульс")} {reading.Pulse?.ToString() ?? T("n/a", "н/д")}",
            Foreground = GetSelectionBrush(),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });

        root.Children.Add(new TextBlock
        {
            Text = T("Correct values from the source photo, then save.", "Исправьте значения по исходному фото и сохраните."),
            Foreground = (Brush)FindResource("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var sysBox = AddEditField(root, T("Systolic / SYS", "Систолическое / SYS"), reading.Systolic.ToString());
        var diaBox = AddEditField(root, T("Diastolic / DIA", "Диастолическое / DIA"), reading.Diastolic.ToString());
        var pulseBox = AddEditField(root, T("Pulse", "Пульс"), reading.Pulse?.ToString() ?? string.Empty);

        var buttons = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cancelButton = new Button
        {
            Content = T("Cancel", "Отмена"),
            Margin = new Thickness(0, 0, 6, 0),
            IsCancel = true
        };
        var saveButton = new Button
        {
            Content = T("Save", "Сохранить"),
            Margin = new Thickness(6, 0, 0, 0),
            IsDefault = true
        };
        Grid.SetColumn(saveButton, 1);
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(saveButton);
        root.Children.Add(buttons);

        PressureReading? edited = null;
        saveButton.Click += (_, _) =>
        {
            if (!int.TryParse(sysBox.Text.Trim(), out var sys)
                || !int.TryParse(diaBox.Text.Trim(), out var dia))
            {
                MessageBox.Show(dialog, T("SYS and DIA must be numbers.", "SYS и DIA должны быть числами."), T("Bad values", "Неверные значения"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int? pulse = null;
            if (!string.IsNullOrWhiteSpace(pulseBox.Text))
            {
                if (!int.TryParse(pulseBox.Text.Trim(), out var parsedPulse))
                {
                    MessageBox.Show(dialog, T("Pulse must be a number or empty.", "Пульс должен быть числом или пустым."), T("Bad values", "Неверные значения"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                pulse = parsedPulse;
            }

            edited = reading with
            {
                Systolic = sys,
                Diastolic = dia,
                Pulse = pulse,
                Confidence = 1.0
            };
            dialog.DialogResult = true;
        };

        dialog.Content = new Border
        {
            Background = (Brush)FindResource("ControlBrush"),
            BorderBrush = (Brush)FindResource("BorderLightBrush"),
            BorderThickness = new Thickness(1),
            Child = root
        };
        dialog.ShowDialog();
        return edited;
    }

    private System.Windows.Controls.TextBox AddEditField(System.Windows.Controls.Panel root, string label, string value)
    {
        root.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = (Brush)FindResource("TextBrush"),
            Margin = new Thickness(0, 8, 0, 3)
        });

        var textBox = new System.Windows.Controls.TextBox
        {
            Text = value,
            Background = (Brush)FindResource("ControlDarkBrush"),
            Foreground = (Brush)FindResource("TextLightBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            Padding = new Thickness(8, 5, 8, 5)
        };
        root.Children.Add(textBox);
        return textBox;
    }

    private string BuildRecommendationText(IReadOnlyList<PressureReading> readings)
    {
        var averageSys = readings.Average(reading => reading.Systolic);
        var averageDia = readings.Average(reading => reading.Diastolic);
        var latest = readings[^1];
        var first = readings[0];
        var sysTrend = latest.Systolic - first.Systolic;
        var diaTrend = latest.Diastolic - first.Diastolic;

        var level = averageSys >= 140 || averageDia >= 90
            ? T("Average values are high. Consider discussing this trend with a clinician.", "Средние значения высокие. Стоит обсудить тенденцию с врачом.")
            : averageSys >= 130 || averageDia >= 85
                ? T("Average values are elevated. Keep measuring regularly and watch the trend.", "Средние значения повышены. Продолжайте регулярные измерения и следите за трендом.")
                : T("Average values are in a calmer range for this dataset.", "Средние значения в более спокойном диапазоне для этих данных.");

        var trend = sysTrend > 5 || diaTrend > 5
            ? T("The latest readings are trending upward.", "Последние измерения идут вверх.")
            : sysTrend < -5 || diaTrend < -5
                ? T("The latest readings are trending downward.", "Последние измерения идут вниз.")
                : T("The trend is mostly stable.", "Тренд в основном стабильный.");

        return $"{level} {trend}";
    }

    private IReadOnlyList<string> BuildPdfReportLines(IReadOnlyList<PressureReading> readings)
    {
        var averageSys = readings.Average(reading => reading.Systolic);
        var averageDia = readings.Average(reading => reading.Diastolic);
        var averagePulse = readings.Where(reading => reading.Pulse is not null).Select(reading => reading.Pulse!.Value).DefaultIfEmpty().Average();

        var lines = new List<string>
        {
            "PrsMon Blood Pressure Report",
            $"Exported: {DateTimeOffset.Now:yyyy-MM-dd HH:mm}",
            $"Range: {_chartRange}",
            $"Readings: {readings.Count}",
            $"Average SYS/DIA: {averageSys:F1}/{averageDia:F1} mmHg",
            $"Average pulse: {(averagePulse <= 0 ? "n/a" : $"{averagePulse:F1} bpm")}",
            $"Recommendation: {ToPdfSafe(BuildRecommendationText(readings))}",
            "",
            "Measurements:"
        };

        lines.AddRange(readings.TakeLast(40).Select(reading =>
            $"{reading.MeasuredAt.ToLocalTime():yyyy-MM-dd HH:mm}  {reading.Systolic}/{reading.Diastolic}  pulse {reading.Pulse?.ToString() ?? "n/a"}"));
        return lines;
    }

    private static string ToPdfSafe(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(ch <= 127 ? ch : '?');
        }
        return builder.ToString();
    }

    private static void WriteSimplePdf(string path, IReadOnlyList<string> lines)
    {
        var content = new StringBuilder();
        content.AppendLine("BT");
        content.AppendLine("/F1 12 Tf");
        content.AppendLine("50 790 Td");
        foreach (var line in lines.Take(55))
        {
            content.Append('(').Append(EscapePdfText(ToPdfSafe(line))).AppendLine(") Tj");
            content.AppendLine("0 -14 Td");
        }
        content.AppendLine("ET");

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(content.ToString())} >>\nstream\n{content}endstream"
        };

        using var stream = File.Create(path);
        using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\n" };
        writer.WriteLine("%PDF-1.4");
        var offsets = new List<long> { 0 };
        for (var index = 0; index < objects.Count; index++)
        {
            writer.Flush();
            offsets.Add(stream.Position);
            writer.WriteLine($"{index + 1} 0 obj");
            writer.WriteLine(objects[index]);
            writer.WriteLine("endobj");
        }

        writer.Flush();
        var xrefOffset = stream.Position;
        writer.WriteLine("xref");
        writer.WriteLine($"0 {objects.Count + 1}");
        writer.WriteLine("0000000000 65535 f ");
        foreach (var offset in offsets.Skip(1))
        {
            writer.WriteLine($"{offset:0000000000} 00000 n ");
        }
        writer.WriteLine("trailer");
        writer.WriteLine($"<< /Size {objects.Count + 1} /Root 1 0 R >>");
        writer.WriteLine("startxref");
        writer.WriteLine(xrefOffset);
        writer.WriteLine("%%EOF");
    }

    private static string EscapePdfText(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);

    private async void OnMobilePollTimerTick(object? sender, EventArgs e)
    {
        await PullFromConnectedMobileAndPromptAsync(showNoDeviceMessage: false);
    }

    private async Task PromptAndImportPendingAsync(int pendingCount)
    {
        if (_syncPromptOpen || _syncImportRunning)
        {
            return;
        }

        _syncPromptOpen = true;
        UpdateSyncStatus(string.Format(T("{0} mobile reading(s) waiting for sync.", "Ожидают синхронизации измерения телефона: {0}."), pendingCount), isPending: true);

        try
        {
            var result = MessageBox.Show(
                string.Format(T("Found {0} mobile reading(s) from PrsMon Mobile.\n\nImport them now and update the dashboard?", "Найдено измерений PrsMon Mobile: {0}.\n\nИмпортировать сейчас и обновить панель?"), pendingCount),
                T("PrsMon Mobile Sync", "PrsMon Mobile Sync"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes)
            {
                UpdateSyncStatus(string.Format(T("{0} mobile reading(s) waiting. Click USB Sync to import by cable.", "Ожидают измерения телефона: {0}. Нажмите USB Sync для импорта по кабелю."), pendingCount), isPending: true);
                return;
            }
        }
        finally
        {
            _syncPromptOpen = false;
        }

        await ImportPendingReadingsAsync();
    }

    private async Task ImportPendingReadingsAsync()
    {
        if (_syncImportRunning)
        {
            return;
        }

        _syncImportRunning = true;
        UpdateSyncStatus(T("Importing mobile readings...", "Импортирую измерения телефона..."), isPending: true);

        try
        {
            var imported = await _watcher.ImportPendingAsync(CancellationToken.None);
            await RefreshHistoryListAsync();

            if (_readings.Count > 0)
            {
                SelectReading(_readings[0]);
            }

            UpdateSyncStatus(imported > 0
                ? string.Format(T("Imported {0} mobile reading(s).", "Импортировано измерений: {0}."), imported)
                : T("No new mobile readings imported.", "Новых измерений не импортировано."));

            if (imported > 0 && !string.IsNullOrWhiteSpace(_lastConnectedDevice))
            {
                await ClearMobileOutboxAsync(_lastConnectedDevice);
            }
        }
        catch (Exception ex)
        {
            UpdateSyncStatus(T("Mobile sync failed.", "Синхронизация телефона не удалась."), isError: true);
            MessageBox.Show(
                string.Format(T("Failed to import mobile readings:\n{0}", "Не удалось импортировать измерения телефона:\n{0}"), ex.Message),
                T("Mobile Sync Error", "Ошибка синхронизации телефона"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _syncImportRunning = false;
        }
    }

    private void UpdateSyncStatus(string? message = null, bool isPending = false, bool isError = false)
    {
        SyncStatusText.Text = message ?? string.Format(T("Home sync ready on {0} network(s). LAN Discovery UDP {1}.", "Домашняя синхронизация готова в сетях: {0}. LAN Discovery UDP {1}."), _localSyncAddresses.Count, LanDiscoveryResponder.DiscoveryPort);
        PairingEndpointText.Text = string.Format(T("Endpoints: {0}", "Endpoints: {0}"), string.Join(", ", _localSyncAddresses.Select(GetLocalSyncEndpoint)));
        PairingKeyText.Text = !string.IsNullOrWhiteSpace(_activePairingCode) && DateTimeOffset.Now <= _activePairingCodeExpiresAt
            ? string.Format(T("Pairing PSK: {0}", "PSK: {0}"), _activePairingCode)
            : T("Pairing: press Pair Phone", "Сопряжение: нажмите Подключить телефон");
        SyncStatusDot.Fill = new SolidColorBrush(isError
            ? Color.FromRgb(255, 48, 0)
            : isPending
                ? Color.FromRgb(231, 134, 35)
                : Color.FromRgb(205, 255, 181));
    }

    private void UpdateConnectivityDoctorStatus()
    {
        if (_wifiReceiver.ActiveListenerCount == 0)
        {
            UpdateSyncStatus(
                T("Home sync is blocked: desktop could not open the Wi-Fi sync port. Check Windows Firewall or restart PrsMon.", "Домашняя синхронизация заблокирована: ПК не смог открыть порт Wi-Fi sync. Проверьте Windows Firewall или перезапустите PrsMon."),
                isError: true);
            return;
        }

        if (_lanDiscovery.ActiveResponderCount == 0)
        {
            UpdateSyncStatus(
                T("Sync API is ready, but automatic phone discovery is blocked. Phone can still use a remembered trusted endpoint.", "Sync API готов, но автообнаружение телефона заблокировано. Телефон всё ещё может использовать сохранённый доверенный endpoint."),
                isPending: true);
            return;
        }

        if (_wifiReceiver.BindingErrors.Count > 0 || _lanDiscovery.BindingErrors.Count > 0)
        {
            UpdateSyncStatus(
                string.Format(T("Home sync is ready on {0} network(s). Some network adapters were skipped.", "Домашняя синхронизация готова в сетях: {0}. Некоторые сетевые адаптеры пропущены."), _wifiReceiver.ActiveListenerCount),
                isPending: true);
            return;
        }

        UpdateSyncStatus();
    }

    private async Task PullFromConnectedMobileAndPromptAsync(bool showNoDeviceMessage)
    {
        if (_mobilePullRunning)
        {
            return;
        }

        _mobilePullRunning = true;

        try
        {
            var adbPath = FindAdbPath();
            if (adbPath is null)
            {
                UpdateSyncStatus(
                    showNoDeviceMessage ? T("ADB not found. USB mobile dump is unavailable.", "ADB не найден. USB-выгрузка с телефона недоступна.") : null,
                    isError: showNoDeviceMessage);
                if (showNoDeviceMessage)
                {
                    MessageBox.Show(
                        T("ADB was not found on this PC, so PrsMon cannot dump data directly from the connected Android phone.\n\nWi-Fi sync can still work through Pair Phone.", "ADB не найден на этом ПК, поэтому PrsMon не может напрямую выгрузить данные с Android по USB.\n\nWi-Fi синхронизация всё ещё доступна через Подключить телефон."),
                        T("Mobile Sync", "Синхронизация телефона"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                return;
            }

            var devices = await GetConnectedAdbDevicesAsync(adbPath);
            var device = devices.FirstOrDefault();
            if (device is null)
            {
                if (showNoDeviceMessage)
                {
                    MessageBox.Show(
                        T("No authorized Android device found via ADB.\n\nConnect the phone by USB, enable USB debugging, and accept the authorization prompt on the phone.", "Авторизованное Android-устройство через ADB не найдено.\n\nПодключите телефон по USB, включите USB debugging и подтвердите авторизацию на телефоне."),
                        T("Mobile Sync", "Синхронизация телефона"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                UpdateSyncStatus(showNoDeviceMessage ? T("No authorized mobile device connected.", "Авторизованный телефон не подключён.") : null);
                return;
            }

            _lastConnectedDevice = device;
            UpdateSyncStatus(string.Format(T("Mobile connected: {0}. Pulling PrsMonSync...", "Телефон подключён: {0}. Выгружаю PrsMonSync..."), device), isPending: true);

            Directory.CreateDirectory(_inboxDir);
            var pull = await RunProcessAsync(
                adbPath,
                $"-s {device} pull /sdcard/Documents/PrsMonSync/. \"{_inboxDir}\"",
                timeout: TimeSpan.FromSeconds(20));

            if (pull.ExitCode != 0 && !pull.Output.Contains("No such file", StringComparison.OrdinalIgnoreCase))
            {
                UpdateSyncStatus(T("Mobile pull failed.", "USB-выгрузка не удалась."), isError: true);
                if (showNoDeviceMessage)
                {
                    MessageBox.Show(pull.Output, "Mobile Pull Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            var pending = _watcher.CountPendingReadings();
            if (pending > 0)
            {
                await PromptAndImportPendingAsync(pending);
            }
            else
            {
                UpdateSyncStatus(string.Format(T("Mobile connected: {0}. No readings waiting.", "Телефон подключён: {0}. Ожидающих измерений нет."), device));
            }
        }
        finally
        {
            _mobilePullRunning = false;
        }
    }

    private async Task<WifiSyncResponse> HandleWifiSyncRequestAsync(WifiSyncRequest request)
    {
        var operation = Dispatcher.InvokeAsync(() => ValidateAndSaveWifiRequestAsync(request));
        return await await operation.Task;
    }

    private async Task<WifiSyncResponse> ValidateAndSaveWifiRequestAsync(WifiSyncRequest request)
    {
        var payload = request.Payload;
        if (!_trustedDeviceTokens.TryGetValue(payload.DeviceId, out var expectedToken)
            || !string.Equals(expectedToken, request.Key, StringComparison.Ordinal))
        {
            UpdateSyncStatus(T("Wi-Fi sync rejected: device token changed or is not paired.", "Wi-Fi синхронизация отклонена: токен устройства изменился или устройство не сопряжено."), isError: true);
            return new WifiSyncResponse(false, false, T("Device is not paired or token changed. Pair again.", "Устройство не сопряжено или токен изменился. Выполните сопряжение заново."));
        }

        return await PromptAndSaveWifiPayloadAsync(payload);
    }

    private async Task<WifiPairingResponse> HandleWifiPairingAsync(WifiPairingRequest request)
    {
        var operation = Dispatcher.InvokeAsync(() => PromptPairingAsync(request));
        return await await operation.Task;
    }

    private Task<WifiStatusResponse> HandleWifiStatusAsync(WifiStatusRequest request)
    {
        var deviceId = request.DeviceId ?? string.Empty;
        var paired = !string.IsNullOrWhiteSpace(deviceId)
            && !string.IsNullOrWhiteSpace(request.Key)
            && _trustedDeviceTokens.TryGetValue(deviceId, out var expectedToken)
            && string.Equals(expectedToken, request.Key, StringComparison.Ordinal);

        return Task.FromResult(new WifiStatusResponse(
            Available: true,
            Paired: paired,
            Environment.MachineName,
            paired
                ? T("Trusted desktop is ready.", "Доверенный ПК готов.")
                : T("Desktop is reachable. Pairing is required.", "ПК доступен. Нужно сопряжение."),
            GetLocalSyncEndpoint()));
    }

    private Task<WifiPairingResponse> PromptPairingAsync(WifiPairingRequest request)
    {
        if (string.IsNullOrWhiteSpace(_activePairingCode)
            || DateTimeOffset.Now > _activePairingCodeExpiresAt
            || !string.Equals(request.Key.Trim(), _activePairingCode, StringComparison.OrdinalIgnoreCase))
        {
            UpdateSyncStatus(T("Pairing PSK is invalid or expired.", "PSK-фраза сопряжения неверна или истекла."), isError: true);
            return Task.FromResult(new WifiPairingResponse(false, T("Pairing PSK is invalid or expired.", "PSK-фраза сопряжения неверна или истекла.")));
        }

        UpdateSyncStatus(string.Format(T("Pairing request from {0}. Waiting for confirmation...", "Запрос сопряжения от {0}. Ожидаю подтверждения..."), request.DeviceName), isPending: true);
        var result = MessageBox.Show(
            string.Format(T("Allow this mobile device to sync with PrsMon Desktop?\n\nDevice: {0}\nId: {1}\nPairing PSK: {2}\n\nFuture readings from this paired device will be imported automatically while its hidden device token matches.", "Разрешить этому телефону синхронизироваться с PrsMon Desktop?\n\nУстройство: {0}\nId: {1}\nPSK: {2}\n\nБудущие измерения с этого устройства будут импортироваться автоматически, пока совпадает скрытый токен устройства."), request.DeviceName, request.DeviceId, request.Key),
            T("PrsMon Pairing", "Сопряжение PrsMon"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            UpdateSyncStatus(T("Pairing rejected. Mobile will not save desktop settings.", "Сопряжение отклонено. Телефон не сохранит настройки ПК."), isPending: true);
            return Task.FromResult(new WifiPairingResponse(false, T("Pairing rejected by desktop.", "Сопряжение отклонено на ПК.")));
        }

        var deviceToken = GenerateDeviceSyncToken();
        TrustDevice(request.DeviceId, deviceToken);
        _activePairingCode = null;
        UpdateSyncStatus(string.Format(T("Paired mobile device: {0}.", "Телефон сопряжён: {0}."), request.DeviceName));
        return Task.FromResult(new WifiPairingResponse(true, T("Paired with desktop.", "Сопряжено с ПК."), deviceToken));
    }

    private async Task<WifiSyncResponse> PromptAndSaveWifiPayloadAsync(PrsMon.Infrastructure.Sync.ReadingSyncPayload payload)
    {
        var trustedDevice = _trustedDeviceTokens.ContainsKey(payload.DeviceId);
        if (!trustedDevice && (_syncPromptOpen || _syncImportRunning))
        {
            return new WifiSyncResponse(false, false, "Desktop sync is busy.");
        }

        if (!trustedDevice)
        {
            _syncPromptOpen = true;
            try
            {
                UpdateSyncStatus(
                    $"Wi-Fi reading waiting: {payload.Systolic}/{payload.Diastolic}, pulse {payload.Pulse?.ToString() ?? "n/a"}.",
                    isPending: true);

                var result = MessageBox.Show(
                    string.Format(T("Phone {0} sent a PrsMon reading over Wi-Fi.\n\n{1}/{2}, pulse {3}\nMeasured: {4:f}\n\nImport it now?", "Телефон {0} отправил измерение PrsMon по Wi-Fi.\n\n{1}/{2}, пульс {3}\nИзмерено: {4:f}\n\nИмпортировать сейчас?"), payload.DeviceId, payload.Systolic, payload.Diastolic, payload.Pulse?.ToString() ?? T("n/a", "н/д"), payload.MeasuredAt.ToLocalTime()),
                    T("PrsMon Wi-Fi Sync", "PrsMon Wi-Fi Sync"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result != MessageBoxResult.Yes)
                {
                    UpdateSyncStatus(T("Wi-Fi reading rejected. Mobile will keep it queued.", "Wi-Fi измерение отклонено. Телефон оставит его в очереди."), isPending: true);
                    return new WifiSyncResponse(false, false, T("Rejected by desktop user.", "Отклонено пользователем ПК."));
                }
            }
            finally
            {
                _syncPromptOpen = false;
            }
        }

        try
        {
            var archivedPhotoId = await ArchiveWifiPhotoAsync(payload);
            var reading = payload.ToReading(archivedPhotoId);
            await _repository.SaveAsync(reading, CancellationToken.None);
            await RefreshHistoryListAsync();
            SelectReading(reading);
            UpdateSyncStatus(trustedDevice
                ? string.Format(T("Auto-imported Wi-Fi reading: {0}/{1}.", "Автоматически импортировано Wi-Fi измерение: {0}/{1}."), reading.Systolic, reading.Diastolic)
                : string.Format(T("Imported Wi-Fi reading: {0}/{1}.", "Импортировано Wi-Fi измерение: {0}/{1}."), reading.Systolic, reading.Diastolic));
            return new WifiSyncResponse(true, true, "Saved to desktop.");
        }
        catch (Exception ex)
        {
            UpdateSyncStatus(T("Wi-Fi sync save failed.", "Сохранение Wi-Fi синхронизации не удалось."), isError: true);
            return new WifiSyncResponse(true, false, ex.Message);
        }
    }

    private async Task<string?> ArchiveWifiPhotoAsync(PrsMon.Infrastructure.Sync.ReadingSyncPayload payload)
    {
        if (string.IsNullOrWhiteSpace(payload.PhotoBase64))
        {
            return null;
        }

        var photoBytes = Convert.FromBase64String(payload.PhotoBase64);
        if (!string.IsNullOrWhiteSpace(payload.PhotoSha256))
        {
            var hash = Convert.ToHexString(SHA256.HashData(photoBytes)).ToLowerInvariant();
            if (!string.Equals(hash, payload.PhotoSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Photo hash mismatch.");
            }
        }

        Directory.CreateDirectory(_photoArchiveDir);
        var extension = System.IO.Path.GetExtension(payload.PhotoFileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".jpg";
        }

        var archivedPhotoId = $"{Guid.NewGuid():N}{extension}";
        var targetPath = System.IO.Path.Combine(_photoArchiveDir, archivedPhotoId);
        await File.WriteAllBytesAsync(targetPath, photoBytes);
        return archivedPhotoId;
    }

    private static IPAddress GetPreferredLocalAddress()
    {
        try
        {
            return Dns.GetHostEntry(Dns.GetHostName())
                .AddressList
                .FirstOrDefault(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(address))
                ?? IPAddress.Loopback;
        }
        catch
        {
            return IPAddress.Loopback;
        }
    }

    private static string GetPreferredLocalIp() =>
        GetPreferredLocalAddress().ToString();

    private string GetLocalSyncEndpoint() =>
        $"http://{GetPreferredLocalIp()}:{WifiSyncPort}/sync";

    private string GetLocalSyncEndpoint(IPAddress address) =>
        $"http://{address}:{WifiSyncPort}/sync";

    private static string GeneratePairingPsk()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789-_.";
        Span<char> chars = stackalloc char[20];
        Span<byte> bytes = stackalloc byte[20];
        RandomNumberGenerator.Fill(bytes);
        for (var index = 0; index < chars.Length; index++)
        {
            chars[index] = alphabet[bytes[index] % alphabet.Length];
        }

        return new string(chars);
    }

    private static string GenerateDeviceSyncToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace("+", "-", StringComparison.Ordinal)
            .Replace("/", "_", StringComparison.Ordinal);
    }

    private static string T(string english, string russian) =>
        DesktopLanguageService.Text(english, russian);

    private static string LocalizePeriod(MeasurementPeriod period) =>
        period == MeasurementPeriod.Morning
            ? T("Morning", "Утро")
            : T("Evening", "Вечер");

    private static string? FindAdbPath()
    {
        var pathEntries = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        foreach (var entry in pathEntries)
        {
            var candidate = System.IO.Path.Combine(entry.Trim('"'), "adb.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            System.IO.Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe"),
            @"C:\Android\Sdk\platform-tools\adb.exe",
            @"C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe"
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private void LoadTrustedDevices()
    {
        if (!File.Exists(_trustedDevicesPath))
        {
            return;
        }

        foreach (var line in File.ReadAllLines(_trustedDevicesPath))
        {
            var parts = line.Split('|', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2
                && !string.IsNullOrWhiteSpace(parts[0])
                && !string.IsNullOrWhiteSpace(parts[1]))
            {
                _trustedDeviceTokens[parts[0]] = parts[1];
            }
        }
    }

    private void TrustDevice(string deviceId, string token)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        _trustedDeviceTokens[deviceId] = token;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_trustedDevicesPath)!);
        File.WriteAllLines(
            _trustedDevicesPath,
            _trustedDeviceTokens
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}|{pair.Value}"));
    }

    private static async Task<IReadOnlyList<string>> GetConnectedAdbDevicesAsync(string adbPath)
    {
        var result = await RunProcessAsync(adbPath, "devices", timeout: TimeSpan.FromSeconds(10));
        if (result.ExitCode != 0)
        {
            return [];
        }

        return result.Output
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.EndsWith("\tdevice", StringComparison.Ordinal))
            .Select(line => line.Split('\t')[0])
            .Where(serial => !string.IsNullOrWhiteSpace(serial))
            .ToArray();
    }

    private async Task ClearMobileOutboxAsync(string device)
    {
        var adbPath = FindAdbPath();
        if (adbPath is null)
        {
            return;
        }

        await RunProcessAsync(
            adbPath,
            $"-s {device} shell rm -f /sdcard/Documents/PrsMonSync/reading_*.json /sdcard/Documents/PrsMonSync/photo_*.jpg",
            timeout: TimeSpan.FromSeconds(10));
    }

    private static async Task<ProcessResult> RunProcessAsync(string fileName, string arguments, TimeSpan timeout)
    {
        var output = new StringBuilder();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null) output.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) output.AppendLine(e.Data);
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var exited = await Task.Run(() => process.WaitForExit((int)timeout.TotalMilliseconds));
        if (!exited)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore kill race.
            }

            return new ProcessResult(-1, output + "Timed out.");
        }

        return new ProcessResult(process.ExitCode, output.ToString());
    }

    protected override void OnClosed(EventArgs e)
    {
        _mobilePollTimer.Stop();
        _mobilePollTimer.Tick -= OnMobilePollTimerTick;
        _lanDiscovery.Dispose();
        _wifiReceiver.Dispose();
        _watcher.ReadingImported -= OnReadingImported;
        _watcher.PendingReadingsDetected -= OnPendingReadingsDetected;
        _watcher.Dispose();
        base.OnClosed(e);
    }
}

internal sealed record ProcessResult(int ExitCode, string Output);

internal static class DateTimeOffsetExtensions
{
    public static string LocalTime(this DateTimeOffset dto)
    {
        return dto.ToLocalTime().ToString("g");
    }
}
