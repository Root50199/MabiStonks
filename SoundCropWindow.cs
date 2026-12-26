using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TuanTimer;

internal sealed class SoundCropWindow : Window
{
    private readonly string source, directory;
    private readonly CancellationTokenSource cancellation = new();
    private readonly CancellationToken token;
    private readonly TextBox start = new() { Width = 90, Margin = new Thickness(4) };
    private readonly TextBox end = new() { Width = 90, Margin = new Thickness(4) };
    private readonly Slider startSlider = new() { Minimum = 0, Margin = new Thickness(6) };
    private readonly Slider endSlider = new() { Minimum = 0, Margin = new Thickness(6) };
    private readonly Slider volume = new() { Minimum = 0, Maximum = 200, Value = 100, Margin = new Thickness(6) };
    private readonly TextBlock volumeText = new() { Width = 55, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox soundName = new() { MaxLength = 60, Margin = new Thickness(4) };
    private readonly TextBlock details = new() { Text = "Loading audio...", Margin = new Thickness(4) };
    private readonly TextBlock error = new() { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
    private readonly StackPanel form = new() { IsEnabled = false };
    private readonly Button save, play;
    private readonly SoundPreview preview;
    private readonly SoundWaveform waveform = new() { Height = 110, Margin = new Thickness(4) };
    private SoundInfo? info;
    private bool updating, busy, closed, loadStarted;
    internal string? SavedSound { get; private set; }

    internal SoundCropWindow(string source, string directory)
    {
        this.source = source;
        this.directory = directory;
        token = cancellation.Token;
        preview = new(value => error.Text = value);
        Title = "MabiStonks - Trim sound bite";
        Width = Math.Min(740, SystemParameters.WorkArea.Width);
        SizeToContent = SizeToContent.Height;
        MinWidth = 480;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(32, 35, 42));
        Foreground = Brushes.White;
        Topmost = true;
        var root = new StackPanel { Margin = new Thickness(12) };
        CompanionFrame.Apply(this, new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Children.Add(new TextBlock { Text = Path.GetFileName(source), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
        root.Children.Add(details);
        root.Children.Add(form);
        form.Children.Add(new TextBlock { Text = "Drag across the waveform or set start/end times. Volume is saved in the clip; boosting above 100% can clip loud peaks.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) });
        form.Children.Add(waveform);
        AddRange("Start (seconds)", start, startSlider);
        AddRange("End (seconds)", end, endSlider);
        var volumeRow = new DockPanel();
        volumeRow.Children.Add(new TextBlock { Text = "Volume", Width = 105, Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(volumeText, Dock.Right);
        volumeRow.Children.Add(volumeText);
        volumeRow.Children.Add(volume);
        form.Children.Add(volumeRow);
        var nameRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        nameRow.Children.Add(new TextBlock { Text = "Sound name", Width = 105, Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center });
        string stem = SoundGallery.Name(source);
        soundName.Text = stem.Length > 60 ? stem[..60] : stem;
        AutomationProperties.SetName(soundName, "Sound name");
        nameRow.Children.Add(soundName);
        form.Children.Add(nameRow);
        AutomationProperties.SetName(start, "Sound start seconds");
        AutomationProperties.SetName(end, "Sound end seconds");
        AutomationProperties.SetName(startSlider, "Sound start slider");
        AutomationProperties.SetName(endSlider, "Sound end slider");
        AutomationProperties.SetName(volume, "Sound volume percent");
        AutomationProperties.SetName(waveform, "Sound trim waveform");
        root.Children.Add(error);
        var actions = new WrapPanel();
        play = Action("Preview selection", Preview);
        play.IsEnabled = false;
        actions.Children.Add(play);
        actions.Children.Add(Action("Stop", preview.Dispose));
        save = Action("Save sound to gallery", async () => await Save());
        save.IsEnabled = false;
        actions.Children.Add(save);
        actions.Children.Add(Action("Cancel", Close));
        root.Children.Add(actions);
        start.TextChanged += (_, _) => Changed();
        end.TextChanged += (_, _) => Changed();
        volume.ValueChanged += (_, _) => Changed();
        startSlider.ValueChanged += (_, _) => { if (!updating) start.Text = Seconds(startSlider.Value); };
        endSlider.ValueChanged += (_, _) => { if (!updating) end.Text = Seconds(endSlider.Value); };
        waveform.Selected += (from, to) =>
        {
            if (info == null) return;
            updating = true;
            try { start.Text = Seconds(from * info.Duration.TotalSeconds); end.Text = Seconds(to * info.Duration.TotalSeconds); }
            finally { updating = false; }
            Changed();
        };
        Loaded += async (_, _) => await Load();
        Closed += (_, _) => { closed = true; cancellation.Cancel(); cancellation.Dispose(); preview.Dispose(); };
    }

    private void AddRange(string caption, TextBox input, Slider slider)
    {
        var row = new DockPanel();
        row.Children.Add(new TextBlock { Text = caption, Width = 105, Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(input);
        row.Children.Add(slider);
        form.Children.Add(row);
    }

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private async Task Load()
    {
        if (loadStarted) return;
        loadStarted = true;
        try
        {
            var loaded = await Task.Run(() => SoundGallery.Analyze(source, token), token);
            if (closed) return;
            info = loaded;
            updating = true;
            try
            {
                startSlider.Maximum = endSlider.Maximum = info.Duration.TotalSeconds;
                start.Text = "0";
                end.Text = Seconds(info.Duration.TotalSeconds);
            }
            finally { updating = false; }
            details.Text = $"{info.Duration.TotalSeconds:0.###} seconds; {info.SampleRate} Hz; {info.Channels} channel(s).";
            form.IsEnabled = true;
            Changed();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException or COMException)
        {
            if (!closed) { details.Text = ""; error.Text = "Could not open sound: " + ex.Message; }
        }
    }

    private bool Selection(out TimeSpan from, out TimeSpan to, out float gain)
    {
        from = to = TimeSpan.Zero;
        gain = (float)(volume.Value / 100);
        if (info == null) return false;
        if (!double.TryParse(start.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double first) ||
            !double.TryParse(end.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double last) ||
            !double.IsFinite(first) || !double.IsFinite(last) || first < 0 || last <= first || last > info.Duration.TotalSeconds + 0.0000005 ||
            Math.Round(last * info.SampleRate) <= Math.Round(first * info.SampleRate))
        {
            error.Text = "Choose valid start/end seconds inside the sound, with at least one audio sample between them.";
            return false;
        }
        from = TimeSpan.FromSeconds(first);
        to = TimeSpan.FromSeconds(last);
        return true;
    }

    private void Changed()
    {
        if (updating || busy || closed) return;
        preview.Dispose();
        volumeText.Text = $"{volume.Value:0}%";
        bool valid = Selection(out var from, out var to, out var gain);
        play.IsEnabled = save.IsEnabled = valid;
        if (!valid || info == null) return;
        updating = true;
        try { startSlider.Value = from.TotalSeconds; endSlider.Value = Math.Min(to.TotalSeconds, info.Duration.TotalSeconds); }
        finally { updating = false; }
        waveform.Set(info.Peaks, from.TotalSeconds / info.Duration.TotalSeconds, to.TotalSeconds / info.Duration.TotalSeconds, gain);
        error.Text = "";
    }

    private void Preview()
    {
        if (!Selection(out var from, out var to, out var gain)) return;
        try { preview.Play(source, from, to, gain); error.Text = ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException or COMException)
        { error.Text = "Could not preview sound: " + ex.Message; }
    }

    private async Task Save()
    {
        if (busy || !Selection(out var from, out var to, out var gain)) return;
        preview.Dispose();
        busy = true;
        form.IsEnabled = play.IsEnabled = save.IsEnabled = false;
        string name = soundName.Text;
        try
        {
            string path = await Task.Run(() => SoundGallery.SaveClip(source, from, to, gain, name, directory, token), token);
            if (closed)
            {
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Trace.TraceError("Could not remove canceled gallery sound: " + ex.Message); }
                return;
            }
            SavedSound = path;
            DialogResult = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException or COMException)
        { if (!closed) error.Text = "Could not save sound: " + ex.Message; }
        finally
        {
            busy = false;
            if (!closed)
            {
                form.IsEnabled = true;
                play.IsEnabled = save.IsEnabled = Selection(out _, out _, out _);
            }
        }
    }

    private static Button Action(string caption, Action action)
    {
        var button = new Button { Content = caption, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(4) };
        button.Click += (_, _) => action();
        return button;
    }
}

internal sealed class SoundWaveform : FrameworkElement
{
    private float[] peaks = [];
    private double start, end = 1;
    private float gain = 1;
    private double origin;
    private bool selecting;
    internal event Action<double, double>? Selected;

    internal void Set(float[] values, double from, double to, float volume)
    {
        peaks = values; start = from; end = to; gain = volume;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(34, 65, 80)), null,
            new Rect(start * ActualWidth, 0, Math.Max(0, (end - start) * ActualWidth), ActualHeight));
        var pen = new Pen(Brushes.LightSteelBlue, 1);
        for (int i = 0; i < peaks.Length; i++)
        {
            double x = i * ActualWidth / peaks.Length;
            double height = Math.Clamp(peaks[i] * gain, 0, 1) * ActualHeight / 2;
            dc.DrawLine(pen, new Point(x, ActualHeight / 2 - height), new Point(x, ActualHeight / 2 + height));
        }
        var edge = new Pen(Brushes.DeepSkyBlue, 2);
        dc.DrawLine(edge, new Point(start * ActualWidth, 0), new Point(start * ActualWidth, ActualHeight));
        dc.DrawLine(edge, new Point(end * ActualWidth, 0), new Point(end * ActualWidth, ActualHeight));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (ActualWidth <= 0) return;
        origin = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        selecting = CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!selecting || ActualWidth <= 0) return;
        double point = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        Selected?.Invoke(Math.Min(origin, point), Math.Max(origin, point));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        selecting = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => selecting = false;
}
