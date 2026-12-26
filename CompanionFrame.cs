using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace TuanTimer;

internal static class CompanionFrame
{
    internal static void Apply(Window window, UIElement body, TextBlock? heading = null,
        FrameworkElement? indicator = null)
    {
        window.WindowStyle = WindowStyle.None;
        window.Background = new SolidColorBrush(Color.FromRgb(17, 23, 35));
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 38, ResizeBorderThickness = new Thickness(5),
            GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });
        var root = new DockPanel();
        var bar = new DockPanel { Margin = new Thickness(14, 6, 6, 0), Height = 34 };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        WindowChrome.SetIsHitTestVisibleInChrome(controls, true);
        DockPanel.SetDock(controls, Dock.Right);
        bar.Children.Add(controls);
        Button Add(string glyph, string label, Action click)
        {
            var button = new Button { Content = glyph, ToolTip = label, Width = 38, Height = 30,
                FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12,
                BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0) };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => click();
            controls.Children.Add(button);
            return button;
        }
        Add("\uE921", "Minimize", () => SystemCommands.MinimizeWindow(window));
        var maximize = Add("\uE922", "Maximize", () =>
        {
            if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
            else SystemCommands.MaximizeWindow(window);
        });
        void UpdateFrame()
        {
            bool full = window.WindowState == WindowState.Maximized;
            root.Margin = full ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            maximize.Content = full ? "\uE923" : "\uE922";
            maximize.ToolTip = full ? "Restore" : "Maximize";
            AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
        }
        window.StateChanged += (_, _) => UpdateFrame();
        UpdateFrame();
        Add("\uE8BB", "Close", () => SystemCommands.CloseWindow(window));
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(heading ?? new TextBlock { Text = window.Title, FontSize = 18, FontWeight = FontWeights.SemiBold });
        if (indicator != null)
        {
            WindowChrome.SetIsHitTestVisibleInChrome(indicator, true);
            title.Children.Add(indicator);
        }
        bar.Children.Add(title);
        root.Children.Add(body);
        window.Content = root;
    }
}
