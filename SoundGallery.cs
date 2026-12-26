using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NAudio.Wave;

namespace TuanTimer;

internal sealed record SoundInfo(TimeSpan Duration, int SampleRate, int Channels, float[] Peaks);

internal static class SoundGallery
{
    internal const string FileFilter = "Audio files|*.wav;*.mp3;*.wma;*.m4a;*.aac;*.flac|All files|*.*";

    internal static string Name(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        return stem.Length > 33 && stem[^33] == '-' && Guid.TryParseExact(stem[^32..], "N", out _) ? stem[..^33] : stem;
    }

    private static WaveStream Open(string source)
    {
        string path = Path.GetFullPath(source);
        if (!File.Exists(path)) throw new FileNotFoundException("Sound file not found.", path);
        WaveStream reader = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
            ? new WaveFileReader(path) : new MediaFoundationReader(path);
        if (reader is WaveFileReader &&
            !((reader.WaveFormat.Encoding == WaveFormatEncoding.Pcm && reader.WaveFormat.BitsPerSample is 8 or 16 or 24 or 32) ||
              (reader.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat && reader.WaveFormat.BitsPerSample == 32)))
        {
            reader.Dispose();
            reader = new MediaFoundationReader(path);
        }
        var format = reader.WaveFormat;
        if (format.Channels <= 0 || format.SampleRate <= 0 || format.BitsPerSample <= 0 ||
            format.BlockAlign != format.Channels * (format.BitsPerSample / 8))
        {
            reader.Dispose();
            throw new InvalidDataException("The sound has an invalid audio format.");
        }
        return reader;
    }

    internal static SoundInfo Analyze(string source, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var reader = Open(source);
        var format = reader.WaveFormat;
        var samples = reader.ToSampleProvider();
        int channels = reader.WaveFormat.Channels, rate = reader.WaveFormat.SampleRate;
        long estimatedFrames = Math.Max(1, reader.Length / reader.WaveFormat.BlockAlign);
        var peaks = new float[700];
        var buffer = new float[8192];
        long readSamples = 0;
        int count;
        while ((count = samples.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!reader.WaveFormat.Equals(format)) throw new InvalidDataException("Sounds that change audio format midstream are not supported.");
            for (int i = 0; i < count; i++)
            {
                if (!float.IsFinite(buffer[i])) throw new InvalidDataException("The sound contains invalid audio samples.");
                int bin = (int)Math.Min(peaks.Length - 1, (readSamples++ / channels) * peaks.Length / estimatedFrames);
                peaks[bin] = Math.Max(peaks[bin], Math.Abs(buffer[i]));
            }
        }
        long frames = readSamples / channels;
        if (frames == 0) throw new InvalidDataException("The selected file contains no audio.");
        return new(TimeSpan.FromSeconds(frames / (double)rate), rate, channels, peaks);
    }

    internal sealed class Clip : ISampleProvider, IDisposable
    {
        private readonly WaveStream reader;
        private readonly ISampleProvider samples;
        private readonly WaveFormat originalFormat;
        private readonly float gain;
        private readonly CancellationToken cancellation;
        private long remaining;
        private long skip;
        public WaveFormat WaveFormat => samples.WaveFormat;

        internal Clip(WaveStream reader, long first, long frames, float gain, CancellationToken cancellation)
        {
            this.reader = reader;
            originalFormat = reader.WaveFormat;
            samples = reader.ToSampleProvider();
            remaining = checked(frames * reader.WaveFormat.Channels);
            if (reader is WaveFileReader) reader.Position = checked(first * reader.WaveFormat.BlockAlign);
            // Media Foundation seeks to codec frames, not exact decoded samples.
            else skip = checked(first * reader.WaveFormat.Channels);
            this.gain = gain;
            this.cancellation = cancellation;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            cancellation.ThrowIfCancellationRequested();
            if (remaining == 0 || count == 0) return 0;
            while (skip > 0) skip -= ReadSource(buffer, offset, (int)Math.Min(count, skip));
            int read = ReadSource(buffer, offset, (int)Math.Min(count, remaining));
            for (int i = offset; i < offset + read; i++)
            {
                if (!float.IsFinite(buffer[i])) throw new InvalidDataException("The sound contains invalid audio samples.");
                buffer[i] = Math.Clamp(buffer[i] * gain, -1, 1);
            }
            remaining -= read;
            return read;
        }

        private int ReadSource(float[] buffer, int offset, int count)
        {
            cancellation.ThrowIfCancellationRequested();
            int read = samples.Read(buffer, offset, count);
            if (!reader.WaveFormat.Equals(originalFormat)) throw new InvalidDataException("Sounds that change audio format midstream are not supported.");
            if (read == 0) throw new EndOfStreamException("The sound ended before the selected trim endpoint.");
            return read;
        }

        public void Dispose() => reader.Dispose();
    }

    internal static Clip OpenClip(string source, TimeSpan start, TimeSpan end, float gain, CancellationToken cancellation = default)
    {
        if (start < TimeSpan.Zero || end <= start) throw new ArgumentException("Choose an end time after the start time.");
        if (!float.IsFinite(gain) || gain is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(gain), "Volume must be from 0% to 200%.");
        cancellation.ThrowIfCancellationRequested();
        var reader = Open(source);
        bool transferred = false;
        try
        {
            long first = checked((long)Math.Round(start.TotalSeconds * reader.WaveFormat.SampleRate));
            long last = checked((long)Math.Round(end.TotalSeconds * reader.WaveFormat.SampleRate));
            if (last <= first) throw new ArgumentException("Select at least one audio sample.");
            var clip = new Clip(reader, first, last - first, gain, cancellation);
            transferred = true;
            return clip;
        }
        finally { if (!transferred) reader.Dispose(); }
    }

    internal static string SaveClip(string source, TimeSpan start, TimeSpan end, float gain, string name, string directory,
        CancellationToken cancellation = default)
    {
        name = name.Trim();
        if (name.Length is 0 or > 60 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
            throw new ArgumentException("Enter a sound name of 1-60 characters, without folders or trailing dots.");
        using var clip = OpenClip(source, start, end, gain, cancellation);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name + "-" + Guid.NewGuid().ToString("N") + ".wav");
        string temporary = path + ".tmp";
        try
        {
            WaveFileWriter.CreateWaveFile16(temporary, clip);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path);
            return path;
        }
        finally
        {
            if (File.Exists(temporary))
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Trace.TraceError("Could not remove temporary gallery sound: " + ex.Message); }
        }
    }
}

internal sealed class SoundPreview(Action<string> failed) : IDisposable
{
    private WasapiOut? player;
    private SoundGallery.Clip? clip;
    private CancellationTokenSource? cancellation;

    internal void Play(string source, TimeSpan start, TimeSpan end, float gain)
    {
        Dispose();
        var sourceCancellation = new CancellationTokenSource();
        SoundGallery.Clip? input = null;
        WasapiOut? next = null;
        bool started = false;
        try
        {
            input = SoundGallery.OpenClip(source, start, end, gain, sourceCancellation.Token);
            next = new WasapiOut();
            next.Init(input.ToWaveProvider16());
            // Match the existing MediaPlayer alert playback level.
            next.Volume = 0.5f;
            var created = next;
            next.PlaybackStopped += (_, args) =>
            {
                if (!ReferenceEquals(player, created)) return;
                Dispose();
                if (args.Exception != null) failed("Could not preview sound: " + args.Exception.Message);
            };
            clip = input;
            player = next;
            cancellation = sourceCancellation;
            next.Play();
            started = true;
        }
        finally
        {
            if (!started)
            {
                player = null;
                clip = null;
                cancellation = null;
                next?.Dispose();
                input?.Dispose();
                sourceCancellation.Dispose();
            }
        }
    }

    public void Dispose()
    {
        var previous = player;
        var input = clip;
        var sourceCancellation = cancellation;
        player = null;
        clip = null;
        cancellation = null;
        sourceCancellation?.Cancel();
        try { previous?.Dispose(); }
        catch (COMException ex) { failed("Could not stop sound preview: " + ex.Message); }
        finally { input?.Dispose(); sourceCancellation?.Dispose(); }
    }
}

internal sealed class SoundGalleryWindow : Window
{
    private readonly string directory;
    private readonly ListBox sounds = new() { MinWidth = 250, DisplayMemberPath = "Name" };
    private readonly TextBlock details = new() { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock error = new() { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
    private readonly SoundPreview preview;
    private SoundInfo? selectedInfo;
    private CancellationTokenSource? selectionCancellation;
    private int selectionVersion;
    private bool closed;
    internal string? SelectedSound { get; private set; }
    private sealed record Entry(string Path, string Name);

    internal SoundGalleryWindow(string directory, string? selected = null)
    {
        this.directory = directory;
        preview = new(value => error.Text = value);
        Title = "MabiStonks - Sound gallery";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(760, SystemParameters.WorkArea.Width);
        Height = Math.Min(520, SystemParameters.WorkArea.Height);
        MinWidth = 480; MinHeight = 300;
        Background = new SolidColorBrush(Color.FromRgb(32, 35, 42));
        Foreground = Brushes.White;
        Topmost = true;
        var root = new DockPanel { Margin = new Thickness(12) };
        CompanionFrame.Apply(this, root);
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        footer.Children.Add(error);
        var actions = new WrapPanel();
        actions.Children.Add(Action("Import and edit...", Import));
        actions.Children.Add(Action("Edit copy...", () =>
        {
            if (sounds.SelectedItem is not Entry entry) { error.Text = "Select a sound first."; return; }
            Edit(entry.Path);
        }));
        actions.Children.Add(Action("Preview", () =>
        {
            if (sounds.SelectedItem is not Entry entry || selectedInfo == null) { error.Text = "Select a valid sound first."; return; }
            try { preview.Play(entry.Path, TimeSpan.Zero, selectedInfo.Duration, 1); error.Text = ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException or COMException)
            { error.Text = "Could not preview sound: " + ex.Message; }
        }));
        actions.Children.Add(Action("Stop", preview.Dispose));
        actions.Children.Add(Action("Use selected sound", () =>
        {
            if (sounds.SelectedItem is not Entry entry || selectedInfo == null) { error.Text = "Select a valid gallery sound first."; return; }
            if (!File.Exists(entry.Path)) { error.Text = "That sound no longer exists. Import it again."; return; }
            SelectedSound = entry.Path;
            DialogResult = true;
        }));
        actions.Children.Add(Action("Cancel", Close));
        footer.Children.Add(actions);
        root.Children.Add(footer);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetName(sounds, "Gallery sounds");
        grid.Children.Add(sounds);
        Grid.SetColumn(details, 1);
        grid.Children.Add(details);
        root.Children.Add(grid);
        sounds.SelectionChanged += async (_, _) => await LoadSelection();
        Closed += (_, _) =>
        {
            closed = true;
            selectionVersion++;
            selectionCancellation?.Cancel();
            selectionCancellation?.Dispose();
            preview.Dispose();
        };
        Reload(selected);
    }

    private async Task LoadSelection()
    {
        preview.Dispose();
        selectionCancellation?.Cancel();
        selectionCancellation?.Dispose();
        selectionCancellation = new();
        var token = selectionCancellation.Token;
        selectedInfo = null;
        int version = ++selectionVersion;
        details.Text = "";
        if (sounds.SelectedItem is not Entry entry) return;
        details.Text = "Loading sound...";
        try
        {
            var info = await Task.Run(() => SoundGallery.Analyze(entry.Path, token), token);
            if (closed || version != selectionVersion) return;
            selectedInfo = info;
            details.Text = $"{entry.Name}\n\n{info.Duration.TotalSeconds:0.###} seconds\n{info.SampleRate} Hz, {info.Channels} channel(s)\n\nTrim and volume are saved in the WAV file; the original is not needed.";
            error.Text = "";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or InvalidOperationException or COMException)
        {
            if (!closed && version == selectionVersion) { details.Text = ""; error.Text = "Could not load gallery sound: " + ex.Message; }
        }
    }

    private void Reload(string? selected = null)
    {
        try
        {
            sounds.ItemsSource = Directory.EnumerateFiles(directory, "*.wav").OrderByDescending(File.GetLastWriteTimeUtc)
                .Select(path => new Entry(path, SoundGallery.Name(path))).ToArray();
            sounds.SelectedItem = sounds.Items.Cast<Entry>().FirstOrDefault(entry => entry.Path == selected) ?? sounds.Items.Cast<Entry>().FirstOrDefault();
            if (sounds.Items.Count == 0) error.Text = "No saved sounds yet. Import a sound to trim it and adjust its volume.";
        }
        catch (DirectoryNotFoundException)
        { sounds.ItemsSource = Array.Empty<Entry>(); error.Text = "No saved sounds yet. Import a sound to trim it and adjust its volume."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { error.Text = "Could not read sound gallery: " + ex.Message; }
    }

    private void Import()
    {
        var picker = new OpenFileDialog { Filter = SoundGallery.FileFilter, CheckFileExists = true };
        if (picker.ShowDialog(this) == true) Edit(picker.FileName);
    }

    private void Edit(string source)
    {
        preview.Dispose();
        var edit = new SoundCropWindow(source, directory) { Owner = this };
        if (edit.ShowDialog() == true) Reload(edit.SavedSound);
    }

    private static Button Action(string caption, Action action)
    {
        var button = new Button { Content = caption, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(3) };
        button.Click += (_, _) => action();
        return button;
    }
}
