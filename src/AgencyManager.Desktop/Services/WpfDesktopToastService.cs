using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AgencyManager.Core.Interfaces;

namespace AgencyManager.Desktop.Services;

/// <summary>
/// إشعار سطح مكتب منبثق أصلي على ويندوز (Apple Frosted Toast Window) يظهر فوق شريط المهام حتى عند تصغير البرنامج.
/// </summary>
public sealed class WpfDesktopToastService : IDesktopToastService
{
    public Task ShowToastAsync(string title, string message, Action? onClick = null)
    {
        if (Application.Current?.Dispatcher == null)
        {
            return Task.CompletedTask;
        }

        return Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var toast = BuildToastWindow(title, message, onClick);
            var workArea = SystemParameters.WorkArea;
            toast.Left = workArea.Right - toast.Width - 18;
            toast.Top = workArea.Bottom - toast.Height - 18;
            toast.Show();

            var autoClose = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            autoClose.Tick += (_, _) =>
            {
                autoClose.Stop();
                if (toast.IsVisible) toast.Close();
            };
            toast.Closed += (_, _) => autoClose.Stop();
            autoClose.Start();
        }).Task;
    }

    private static Window BuildToastWindow(string title, string message, Action? onClick)
    {
        var win = new Window
        {
            Width = 360,
            Height = 96,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            FlowDirection = FlowDirection.RightToLeft,
            Cursor = Cursors.Hand
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(245, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, 30, 64, 175)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(6),
            Effect = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = 0.22,
                Color = Color.FromRgb(15, 23, 42)
            }
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        headerPanel.Children.Add(new TextBlock
        {
            Text = "Vivid Pulse",
            FontWeight = FontWeights.ExtraBold,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(30, 64, 175)),
            Margin = new Thickness(0, 0, 8, 0)
        });
        headerPanel.Children.Add(new TextBlock
        {
            Text = "• تنبيه مباشر",
            FontWeight = FontWeights.SemiBold,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(217, 119, 6))
        });

        stack.Children.Add(headerPanel);
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.Bold,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        border.Child = stack;
        win.Content = border;

        win.MouseLeftButtonUp += (_, _) =>
        {
            try
            {
                var main = Application.Current?.MainWindow;
                if (main != null)
                {
                    if (main.WindowState == WindowState.Minimized)
                    {
                        main.WindowState = WindowState.Normal;
                    }
                    main.Activate();
                }
                onClick?.Invoke();
            }
            finally
            {
                win.Close();
            }
        };

        return win;
    }
}
