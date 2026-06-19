using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PrsMon.Desktop;

namespace PrsMon.Desktop.Resources.Styles;

public partial class WindowBaseStyle : ResourceDictionary
{
    private const string WindowPaddingName = "PART_WindowPadding";
    private Window? _window;
    private readonly object _stateLocker = new();
    private bool _inChanging;

    public WindowBaseStyle()
    {
        InitializeComponent();
    }

    private void IconMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1)
        {
            ForTemplatedWindow(sender, w => w.Close());
        }
    }

    private void IconMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            var point = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight));
            ForTemplatedWindow(sender, w => SystemCommands.ShowSystemMenu(w, point));
        }
    }

    private void WindowLoaded(object sender, RoutedEventArgs e)
    {
        _window = (Window)sender;
        AppBranding.ApplyWindowIcon(_window);
        _window.StateChanged += WindowStateChanged;
    }

    private void WindowStateChanged(object? sender, EventArgs e)
    {
        if (_window == null) return;

        if (_window.Template.FindName(WindowPaddingName, _window) is Border containerBorder)
        {
            if (_window.WindowState == WindowState.Maximized && !_inChanging)
            {
                lock (_stateLocker)
                {
                    _inChanging = true;
                    _window.WindowState = WindowState.Normal;
                    _window.WindowState = WindowState.Maximized;
                    _inChanging = false;
                }
                containerBorder.Padding = new Thickness(
                    SystemParameters.WorkArea.Left + 7,
                    SystemParameters.WorkArea.Top + 7,
                    SystemParameters.PrimaryScreenWidth - SystemParameters.WorkArea.Right + 7,
                    SystemParameters.PrimaryScreenHeight - SystemParameters.WorkArea.Bottom + 7);
            }
            else
            {
                containerBorder.Padding = new Thickness(7);
            }
        }
    }

    private void MinimizeButtonClick(object sender, RoutedEventArgs e)
    {
        ForTemplatedWindow(sender, w => w.WindowState = WindowState.Minimized);
    }

    private void MaximizeButtonClick(object sender, RoutedEventArgs e)
    {
        ForTemplatedWindow(sender, w =>
        {
            w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        });
    }

    private void CloseButtonClick(object sender, RoutedEventArgs e)
    {
        ForTemplatedWindow(sender, w => w.Close());
    }

    private static void ForTemplatedWindow(object templateFrameworkElement, Action<Window> action)
    {
        if (templateFrameworkElement is FrameworkElement element && element.TemplatedParent is Window window)
        {
            action(window);
        }
    }
}
