using LibVLCSharp.Shared;
using VlcMediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace NcsPlayer;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll", PreserveSig = true)] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);
    private static readonly string[] MediaExtensions = [".mp4", ".m4v", ".mkv", ".mka", ".mov", ".webm", ".avi", ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".aac", ".flac", ".opus", ".wma", ".ac3", ".eac3", ".dts", ".thd", ".truehd", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".wmv", ".asf", ".3gp", ".flv"];
    private readonly ObservableCollection<string> files = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Forms.Panel? videoSurface;
    private LibVLC? libVlc;
    private VlcMediaPlayer? mediaPlayer;
    private bool suppressSeek;
    private bool suppressQueueSelection;
    private bool draggingSeek;
    private bool muted;
    private bool lightTheme;
    private bool isFullscreen;
    private string? loadedPath;

    public MainWindow()
    {
        InitializeComponent();
        Core.Initialize();
        libVlc = new LibVLC();
        mediaPlayer = new VlcMediaPlayer(libVlc);
        mediaPlayer.EndReached += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (Queue.SelectedIndex + 1 < files.Count) LoadMedia(Queue.SelectedIndex + 1, true);
            else { PauseGraph(); SeekTo(0); }
        });
        mediaPlayer.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() => Status.Text = "This media could not be decoded.");
        Queue.ItemsSource = files;
        timer.Tick += Timer_Tick;
        Loaded += (_, _) => OpenArguments();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        videoSurface = new Forms.Panel { Dock = Forms.DockStyle.Fill, BackColor = System.Drawing.Color.Black };
        videoSurface.Controls.Add(new LibVLCSharp.WinForms.VideoView { Dock = Forms.DockStyle.Fill, MediaPlayer = mediaPlayer });
        VideoHost.Child = videoSurface;
        videoSurface.Resize += (_, _) => ResizeVideo();
        videoSurface.AllowDrop = true;
        videoSurface.DragEnter += (_, e) => e.Effect = e.Data is not null && e.Data.GetDataPresent(Forms.DataFormats.FileDrop) ? Forms.DragDropEffects.Copy : Forms.DragDropEffects.None;
        videoSurface.DragDrop += (_, e) => { if (e.Data?.GetData(Forms.DataFormats.FileDrop) is string[] paths) AddFiles(paths, true); };
        try { var acrylic = 3; DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 38, ref acrylic, sizeof(int)); } catch { }
    }

    private void OpenArguments()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).Where(File.Exists).ToArray();
        if (args.Length > 0) AddFiles(args, true);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Open media files",
            Multiselect = true,
            Filter = "Media files|*.mp4;*.m4v;*.mkv;*.mka;*.mov;*.webm;*.avi;*.mp3;*.wav;*.ogg;*.oga;*.m4a;*.aac;*.flac;*.opus;*.wma;*.ac3;*.eac3;*.dts;*.thd;*.truehd|All files|*.*"
        };
        if (picker.ShowDialog(this) == true) AddFiles(picker.FileNames, true);
    }

    private void AddFiles(IEnumerable<string> paths, bool playFirst)
    {
        var accepted = paths.Where(path => File.Exists(path) && MediaExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).ToArray();
        if (accepted.Length == 0) { Status.Text = "Choose a supported media file."; return; }
        var firstNew = -1;
        foreach (var path in accepted)
        {
            if (files.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            files.Add(path);
            if (firstNew < 0) firstNew = files.Count - 1;
        }
        QueueCount.Text = $"{files.Count} file{(files.Count == 1 ? "" : "s")}";
        QueueEmpty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (playFirst && firstNew >= 0) LoadMedia(firstNew, true);
    }

    private void LoadMedia(int index, bool autoplay)
    {
        if (index < 0 || index >= files.Count || videoSurface is null) return;
        try
        {
            suppressQueueSelection = true;
            Queue.SelectedIndex = index;
            suppressQueueSelection = false;
            var path = files[index];
            ReleaseMedia();
            var audioOnly = new[] { ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".aac", ".flac", ".opus", ".wma" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
            VideoHost.Visibility = audioOnly ? Visibility.Collapsed : Visibility.Visible;
            AudioArtwork.Visibility = audioOnly ? Visibility.Visible : Visibility.Collapsed;
            SubtitlesButton.Visibility = audioOnly ? Visibility.Collapsed : Visibility.Visible;

            EmptyState.Visibility = Visibility.Collapsed;
            loadedPath = path;
            NowPlaying.Text = "  ·  " + Path.GetFileName(path);
            Status.Text = audioOnly ? "Audio ready" : "Video ready";
            ApplyVolume();
            using (var media = new Media(libVlc!, new Uri(path)))
            {
                mediaPlayer!.Media = media;
            }
            Duration.Text = "--:--";
            suppressSeek = true; Seek.Value = 0; suppressSeek = false;
            if (autoplay) PlayGraph();
            else PlayButton.Content = "▶";
        }
        catch (Exception error)
        {
            ReleaseMedia();
            VideoHost.Visibility = Visibility.Collapsed;
            AudioArtwork.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
            Status.Text = "Could not open this media file.";
            NowPlaying.Text = "  ·  " + Path.GetFileName(files[index]);
            System.Windows.MessageBox.Show(this, error.Message, "NCS Player", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PlayGraph()
    {
        if (mediaPlayer is null) return;
        mediaPlayer.Play();
        PlayButton.Content = "Ⅱ";
        Status.Text = VideoHost.Visibility == Visibility.Visible ? "Playing video" : "Playing audio";
        timer.Start();
    }

    private void PauseGraph()
    {
        if (mediaPlayer is null) return;
        mediaPlayer.Pause();
        PlayButton.Content = "▶";
        Status.Text = "Paused";
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (loadedPath is null)
        {
            if (files.Count > 0) LoadMedia(Math.Max(0, Queue.SelectedIndex), true);
            else Open_Click(sender, e);
            return;
        }
        if (PlayButton.Content?.ToString() == "Ⅱ") PauseGraph(); else PlayGraph();
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => LoadMedia(Math.Max(0, Queue.SelectedIndex - 1), true);
    private void Next_Click(object sender, RoutedEventArgs e) => LoadMedia(Math.Min(files.Count - 1, Queue.SelectedIndex + 1), true);
    private void Queue_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!suppressQueueSelection && Queue.SelectedIndex >= 0 && !StringComparer.OrdinalIgnoreCase.Equals(Queue.SelectedItem as string, loadedPath)) LoadMedia(Queue.SelectedIndex, true);
    }
    private void Queue_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Queue.SelectedIndex >= 0) LoadMedia(Queue.SelectedIndex, true);
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (mediaPlayer is null || loadedPath is null) return;
        try
        {
            var duration = mediaPlayer.Length * 10_000;
            var position = mediaPlayer.Time * 10_000;
            Duration.Text = FormatTime(duration);
            Elapsed.Text = FormatTime(position);
            if (!draggingSeek && duration > 0)
            {
                suppressSeek = true;
                Seek.Value = Math.Clamp((double)position / duration, 0, 1);
                suppressSeek = false;
            }
        }
        catch { }
    }

    private void GetDuration(out long duration)
    {
        duration = mediaPlayer is null ? 0 : mediaPlayer.Length * 10_000;
    }

    private static string FormatTime(long mediaTime)
    {
        var seconds = Math.Max(0, mediaTime / 10_000_000);
        return seconds >= 3600 ? TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");
    }

    private void Seek_MouseDown(object sender, MouseButtonEventArgs e) => draggingSeek = true;
    private void Seek_MouseUp(object sender, MouseButtonEventArgs e)
    {
        draggingSeek = false;
        SeekToFraction(Seek.Value);
    }
    private void Seek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!suppressSeek) Elapsed.Text = FormatTime((long)(e.NewValue * GetDurationValue()));
    }
    private long GetDurationValue() => mediaPlayer is null ? 0 : mediaPlayer.Length * 10_000;
    private void SeekToFraction(double fraction)
    {
        var duration = GetDurationValue();
        if (mediaPlayer is null || duration <= 0) return;
        try { mediaPlayer.Time = (long)(Math.Clamp(fraction, 0, 1) * duration / 10_000); } catch { }
    }
    private void SeekTo(double fraction) { suppressSeek = true; Seek.Value = fraction; suppressSeek = false; SeekToFraction(fraction); }

    private void Volume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeText is not null) VolumeText.Text = $"{(int)e.NewValue}%";
        if (Volume is null) return;
        if (mediaPlayer is not null && !muted) ApplyVolume();
    }
    private void ApplyVolume()
    {
        if (mediaPlayer is null) return;
        try { mediaPlayer.Mute = muted; mediaPlayer.Volume = (int)Volume.Value; } catch { }
    }
    private void Mute_Click(object sender, RoutedEventArgs e) { muted = !muted; ApplyVolume(); ((System.Windows.Controls.Button)sender).Content = muted ? "◖×" : "◖))"; }

    private void Subtitles_Click(object sender, RoutedEventArgs e)
    {
        if (mediaPlayer is null || loadedPath is null) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a subtitle file",
            Filter = "Subtitle files|*.srt;*.ass;*.ssa;*.vtt;*.sub|All files|*.*"
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (!mediaPlayer.AddSlave(MediaSlaveType.Subtitle, new Uri(picker.FileName).AbsoluteUri, true))
                Status.Text = "Could not load that subtitle file.";
            else Status.Text = "Subtitle loaded";
        }
        catch (Exception error)
        {
            Status.Text = "Could not load that subtitle file.";
            MessageBox.Show(this, error.Message, "NCS Player", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ResizeVideo()
    {
        // LibVLC's WinForms VideoView tracks its host panel size automatically.
    }

    private void ReleaseMedia()
    {
        timer.Stop();
        try
        {
            if (mediaPlayer is not null)
            {
                mediaPlayer.Stop();
                var current = mediaPlayer.Media;
                mediaPlayer.Media = null;
                current?.Dispose();
            }
        }
        catch { }
        loadedPath = null;
        PlayButton.Content = "▶";
    }

    private void Root_DragEnter(object sender, System.Windows.DragEventArgs e) => e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
    private void Root_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths) AddFiles(paths, true);
    }
    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) Maximize_Click(sender, e); else if (e.ChangedButton == MouseButton.Left) DragMove(); }
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = System.Windows.WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == System.Windows.WindowState.Maximized ? System.Windows.WindowState.Normal : System.Windows.WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!isFullscreen);
    private void SetFullscreen(bool value)
    {
        if (value == isFullscreen) return;
        isFullscreen = value;
        if (value)
        {
            TopBar.Visibility = Visibility.Collapsed;
            Root.RowDefinitions[0].Height = new GridLength(0);
            Root.RowDefinitions[2].Height = new GridLength(0);
            var side = (Border)((Grid)Root.Children[1]).Children[1]; side.Visibility = Visibility.Collapsed;
            ((Grid)((Border)Root.Children[2]).Child).Visibility = Visibility.Collapsed;
            VideoFrame.SetValue(Grid.ColumnSpanProperty, 2);
            WindowState = System.Windows.WindowState.Maximized;
        }
        else
        {
            TopBar.Visibility = Visibility.Visible;
            Root.RowDefinitions[0].Height = new GridLength(50);
            Root.RowDefinitions[2].Height = new GridLength(150);
            var side = (Border)((Grid)Root.Children[1]).Children[1]; side.Visibility = Visibility.Visible;
            ((Grid)((Border)Root.Children[2]).Child).Visibility = Visibility.Visible;
            VideoFrame.SetValue(Grid.ColumnSpanProperty, 1);
            WindowState = System.Windows.WindowState.Normal;
        }
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && isFullscreen) { SetFullscreen(false); e.Handled = true; }
        else if (e.Key == Key.F11 || (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)) { SetFullscreen(!isFullscreen); e.Handled = true; }
        else if (e.Key == Key.Space && !(Keyboard.FocusedElement is System.Windows.Controls.TextBox)) { Play_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Left) SeekToFraction(Seek.Value - 0.02);
        else if (e.Key == Key.Right) SeekToFraction(Seek.Value + 0.02);
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        lightTheme = !lightTheme;
        Root.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#DDE5F0F2" : "#A8121821"));
        TopBar.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#B8C6D9DE" : "#991A2936"));
        PlaylistSurface.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#BFD5D9" : "#A91B2A37"));
        ControlSurface.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#C8DCE0" : "#B21A2936"));
        foreach (var text in Descendants<TextBlock>(Root)) text.Foreground = lightTheme ? new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#28434B")) : new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#D1E1E6"));
        foreach (var button in Descendants<System.Windows.Controls.Button>(Root)) button.Foreground = lightTheme ? new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#28434B")) : new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#D1E1E6"));
        PlayButton.Foreground = Brushes.White;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { ReleaseMedia(); }
        catch { }
        mediaPlayer?.Dispose();
        libVlc?.Dispose();
    }
}
