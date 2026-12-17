using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using VlcMediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NcsPlayer;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll", PreserveSig = true)] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    private static readonly string[] MediaExtensions = [".mp4", ".m4v", ".mkv", ".mka", ".mov", ".webm", ".avi", ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".aac", ".flac", ".opus", ".wma", ".ac3", ".eac3", ".dts", ".thd", ".truehd", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".wmv", ".asf", ".3gp", ".flv"];
    private readonly ObservableCollection<MediaItem> files = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer controlsIdleTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer badgeTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly DispatcherTimer updateCheckTimer = new() { Interval = TimeSpan.FromHours(1) };
    private readonly CancellationTokenSource updateCancellation = new();
    private LibVLC? libVlc;
    private VlcMediaPlayer? mediaPlayer;
    private bool suppressSeek;
    private bool suppressQueueSelection;
    private bool draggingSeek;
    private bool muted;
    private bool lightTheme;
    private bool isFullscreen;
    private bool controlsHidden;
    private bool shuffleEnabled;
    private bool showRemaining;
    private NativePoint lastPointerPosition;
    private DateTime lastPointerActivityUtc;
    private bool pointerPositionInitialized;
    private bool updateCheckInProgress;
    private string? updateZipPath;
    private int repeatMode;
    private float playbackSpeed = 1f;
    private readonly Random random = new();
    private string? loadedPath;

    private sealed record MediaItem(string Path)
    {
        public string Name => System.IO.Path.GetFileName(Path);
    }

    public MainWindow()
    {
        InitializeComponent();
        Core.Initialize();
        libVlc = new LibVLC("--avcodec-hw=none");
        mediaPlayer = new VlcMediaPlayer(libVlc);
        VideoHost.MediaPlayer = mediaPlayer;
        mediaPlayer.EndReached += (_, _) => Dispatcher.BeginInvoke(new Action(HandleMediaEnded));
        mediaPlayer.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() => Status.Text = "This media could not be decoded.");
        Queue.ItemsSource = files;
        timer.Tick += Timer_Tick;
        controlsIdleTimer.Tick += ControlsIdleTimer_Tick;
        badgeTimer.Tick += (_, _) => { badgeTimer.Stop(); CenterPlaybackBadge.Opacity = 0; };
        updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesAsync(force: false);
        Loaded += (_, _) =>
        {
            OpenArguments();
            PrepareUpdateButton();
            updateCheckTimer.Start();
            _ = CheckForUpdatesAsync(force: false);
        };
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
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
            if (files.Any(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, path))) continue;
            files.Add(new MediaItem(path));
            if (firstNew < 0) firstNew = files.Count - 1;
        }
        QueueCount.Text = $"{files.Count} file{(files.Count == 1 ? "" : "s")}";
        QueueEmpty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (playFirst && firstNew >= 0) LoadMedia(firstNew, true);
    }

    private void LoadMedia(int index, bool autoplay)
    {
        if (index < 0 || index >= files.Count) return;
        try
        {
            suppressQueueSelection = true;
            Queue.SelectedIndex = index;
            suppressQueueSelection = false;
            var path = files[index].Path;
            ReleaseMedia();
            var audioOnly = new[] { ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".aac", ".flac", ".opus", ".wma" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
            VideoHost.Visibility = audioOnly ? Visibility.Collapsed : Visibility.Visible;
            AudioArtwork.Visibility = audioOnly ? Visibility.Visible : Visibility.Collapsed;
            SubtitlesButton.IsEnabled = !audioOnly;
            AudioTracksButton.IsEnabled = true;
            StageBadge.Text = audioOnly ? "AUDIO" : "VIDEO";
            StageChapter.Text = files[index].Name;

            EmptyState.Visibility = Visibility.Collapsed;
            loadedPath = path;
            NowPlaying.Text = "  ·  " + Path.GetFileName(path);
            Status.Text = audioOnly ? "Audio ready" : "Video ready";
            ApplyVolume();
            using (var media = new Media(libVlc!, new Uri(path)))
            {
                mediaPlayer!.Media = media;
            }
            mediaPlayer!.SetRate(playbackSpeed);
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
            AudioTracksButton.IsEnabled = false;
            Status.Text = "Could not open this media file.";
            NowPlaying.Text = "  ·  " + files[index].Name;
            System.Windows.MessageBox.Show(this, error.Message, "NCS Player", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PlayGraph()
    {
        if (mediaPlayer is null) return;
        mediaPlayer.Play();
        try { mediaPlayer.SetRate(playbackSpeed); } catch { }
        PlayButton.Content = "Ⅱ";
        CenterPlaybackGlyph.Text = "▶";
        CenterPlaybackBadge.Opacity = 1;
        badgeTimer.Stop(); badgeTimer.Start();
        Status.Text = VideoHost.Visibility == Visibility.Visible ? "Playing video" : "Playing audio";
        timer.Start();
        ShowPlaybackChrome();
        StartPlaybackChromeTracking();
    }

    private void PauseGraph()
    {
        if (mediaPlayer is null) return;
        mediaPlayer.Pause();
        PlayButton.Content = "▶";
        CenterPlaybackGlyph.Text = "Ⅱ";
        CenterPlaybackBadge.Opacity = 1;
        badgeTimer.Stop(); badgeTimer.Start();
        Status.Text = "Paused";
        controlsIdleTimer.Stop();
        SetPlaybackChromeVisible(true);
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

    private void Previous_Click(object sender, RoutedEventArgs e) => PlayAdjacent(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => PlayAdjacent(1);

    private void PlayAdjacent(int direction)
    {
        if (files.Count == 0) return;
        int index;
        if (shuffleEnabled && files.Count > 1)
        {
            do { index = random.Next(files.Count); } while (index == Queue.SelectedIndex);
        }
        else index = (Queue.SelectedIndex + direction + files.Count) % files.Count;
        LoadMedia(index, true);
    }

    private void HandleMediaEnded()
    {
        if (repeatMode == 2) { SeekTo(0); PlayGraph(); return; }
        if ((shuffleEnabled && files.Count > 1) || Queue.SelectedIndex + 1 < files.Count || repeatMode == 1)
        {
            PlayAdjacent(1);
            return;
        }
        PauseGraph();
        SeekTo(0);
    }
    private void Queue_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!suppressQueueSelection && Queue.SelectedIndex >= 0 && Queue.SelectedItem is MediaItem item && !StringComparer.OrdinalIgnoreCase.Equals(item.Path, loadedPath)) LoadMedia(Queue.SelectedIndex, true);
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
            if (showRemaining && duration > 0) Elapsed.Text = "−" + FormatTime(duration - position);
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
    private void Elapsed_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        showRemaining = !showRemaining;
        e.Handled = true;
        Timer_Tick(null, EventArgs.Empty);
    }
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
    private void Mute_Click(object sender, RoutedEventArgs e) { muted = !muted; ApplyVolume(); MuteButton.Content = muted ? "◖×" : "◖))"; }

    private void Back10_Click(object sender, RoutedEventArgs e) => SeekToFraction(Seek.Value - 10_000_000d / Math.Max(1, GetDurationValue()));
    private void Forward10_Click(object sender, RoutedEventArgs e) => SeekToFraction(Seek.Value + 10_000_000d / Math.Max(1, GetDurationValue()));
    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        shuffleEnabled = !shuffleEnabled;
        ShuffleButton.Foreground = shuffleEnabled ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 201, 143)) : new SolidColorBrush(System.Windows.Media.Color.FromRgb(216, 221, 229));
        Status.Text = shuffleEnabled ? "Shuffle on" : "Shuffle off";
    }
    private void Repeat_Click(object sender, RoutedEventArgs e)
    {
        repeatMode = (repeatMode + 1) % 3;
        RepeatButton.Content = repeatMode == 2 ? "↻¹" : "↻";
        RepeatButton.ToolTip = repeatMode == 0 ? "Repeat off" : repeatMode == 1 ? "Repeat all" : "Repeat one";
        RepeatButton.Foreground = repeatMode == 0 ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(216, 221, 229)) : new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 201, 143));
        Status.Text = repeatMode == 0 ? "Repeat off" : repeatMode == 1 ? "Repeat all" : "Repeat one";
    }
    private void Speed_Click(object sender, RoutedEventArgs e)
    {
        float[] speeds = [0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f];
        var next = Array.IndexOf(speeds, playbackSpeed) + 1;
        playbackSpeed = speeds[next % speeds.Length];
        if (mediaPlayer is not null) { try { mediaPlayer.SetRate(playbackSpeed); } catch { } }
        SpeedButton.Content = playbackSpeed.ToString("0.##") + "×";
        Status.Text = "Speed " + SpeedButton.Content;
    }
    private void AudioTracks_Click(object sender, RoutedEventArgs e)
    {
        if (mediaPlayer is null || loadedPath is null) return;
        var menu = new ContextMenu();
        try
        {
            foreach (var track in mediaPlayer.AudioTrackDescription ?? Array.Empty<TrackDescription>())
            {
                var item = new MenuItem { Header = String.IsNullOrWhiteSpace(track.Name) ? $"Audio {track.Id}" : track.Name, IsChecked = mediaPlayer.AudioTrack == track.Id, IsCheckable = true };
                item.Click += (_, _) => { mediaPlayer.SetAudioTrack(track.Id); Status.Text = "Audio track: " + item.Header; };
                menu.Items.Add(item);
            }
        }
        catch { }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No alternate audio tracks", IsEnabled = false });
        menu.PlacementTarget = AudioTracksButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void Subtitles_Click(object sender, RoutedEventArgs e)
    {
        if (mediaPlayer is null || loadedPath is null) return;
        var menu = new ContextMenu();
        var off = new MenuItem { Header = "Off" };
        off.Click += (_, _) => mediaPlayer.SetSpu(-1);
        menu.Items.Add(off);
        try
        {
            foreach (var track in mediaPlayer.SpuDescription ?? Array.Empty<TrackDescription>())
            {
                if (track.Id < 0) continue;
                var item = new MenuItem { Header = String.IsNullOrWhiteSpace(track.Name) ? $"Subtitle {track.Id}" : track.Name };
                item.Click += (_, _) => mediaPlayer.SetSpu(track.Id);
                menu.Items.Add(item);
            }
        }
        catch { }
        menu.Items.Add(new Separator());
        var loadFile = new MenuItem { Header = "Load subtitle file…" };
        loadFile.Click += (_, _) => LoadExternalSubtitle();
        menu.Items.Add(loadFile);
        menu.PlacementTarget = SubtitlesButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void LoadExternalSubtitle()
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

    private void PrepareUpdateButton()
    {
        var currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
        var downloaded = AutoUpdateService.FindDownloadedPackage(currentVersion);
        if (downloaded is null) return;
        updateZipPath = downloaded.Value.Path;
        UpdateButton.Content = "Update ready";
        UpdateButton.ToolTip = $"Version {downloaded.Value.Version} is downloaded. Click to open it.";
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!String.IsNullOrWhiteSpace(updateZipPath) && File.Exists(updateZipPath))
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{updateZipPath}\"") { UseShellExecute = true }); }
            catch { Status.Text = "The downloaded update is in your local NCS Player Updates folder."; }
            return;
        }
        await CheckForUpdatesAsync(force: true);
    }

    private async Task CheckForUpdatesAsync(bool force)
    {
        if (updateCheckInProgress || AutoUpdateService.WasCheckedRecently(force)) return;
        updateCheckInProgress = true;
        var previousContent = UpdateButton.Content;
        UpdateButton.IsEnabled = false;
        if (force) UpdateButton.Content = "Checking…";
        try
        {
            var currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            var update = await AutoUpdateService.FindUpdateAsync(currentVersion, updateCancellation.Token);
            AutoUpdateService.MarkCheckAttempted();
            if (update is null)
            {
                if (force) Status.Text = "NCS Player is up to date.";
                UpdateButton.Content = previousContent;
                return;
            }

            UpdateButton.Content = "Downloading…";
            Status.Text = $"Downloading NCS Player {update.Tag}…";
            updateZipPath = await AutoUpdateService.DownloadAndVerifyAsync(update, updateCancellation.Token);
            UpdateButton.Content = "Update ready";
            UpdateButton.ToolTip = $"Version {update.Version} is downloaded. Click to open it.";
            Status.Text = $"NCS Player {update.Tag} downloaded and verified. Close the app and extract the update package to install it.";
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            AutoUpdateService.MarkCheckAttempted();
            UpdateButton.Content = previousContent;
            if (force) Status.Text = "Could not check for updates. Check your internet connection and try again.";
        }
        finally
        {
            UpdateButton.IsEnabled = true;
            updateCheckInProgress = false;
        }
    }

    private void ReleaseMedia()
    {
        timer.Stop();
        controlsIdleTimer.Stop();
        SetPlaybackChromeVisible(true);
        SubtitlesButton.IsEnabled = false;
        AudioTracksButton.IsEnabled = false;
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
    private void VideoFrame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Stage) || ReferenceEquals(e.OriginalSource, VideoHost)) Play_Click(sender, e);
    }
    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (mediaPlayer?.IsPlaying != true) return;
        RecordPointerActivity();
    }

    private void ControlsIdleTimer_Tick(object? sender, EventArgs e)
    {
        if (mediaPlayer?.IsPlaying != true)
        {
            if (PlayButton.Content?.ToString() != "Ⅱ") controlsIdleTimer.Stop();
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (!GetCursorPos(out var current) || !GetWindowRect(hwnd, out var bounds)) return;
        var insideWindow = current.X >= bounds.Left && current.X < bounds.Right && current.Y >= bounds.Top && current.Y < bounds.Bottom;
        if (insideWindow && (!pointerPositionInitialized || current.X != lastPointerPosition.X || current.Y != lastPointerPosition.Y))
        {
            lastPointerPosition = current;
            pointerPositionInitialized = true;
            lastPointerActivityUtc = DateTime.UtcNow;
            if (controlsHidden) SetPlaybackChromeVisible(true);
        }

        if (controlsHidden || !pointerPositionInitialized) return;
        if (DateTime.UtcNow - lastPointerActivityUtc >= TimeSpan.FromMilliseconds(2200))
        {
            SetPlaybackChromeVisible(false);
        }
    }

    private void StartPlaybackChromeTracking()
    {
        pointerPositionInitialized = GetCursorPos(out lastPointerPosition);
        lastPointerActivityUtc = DateTime.UtcNow;
        SetPlaybackChromeVisible(true);
        controlsIdleTimer.Stop();
        controlsIdleTimer.Start();
    }

    private void RecordPointerActivity()
    {
        if (GetCursorPos(out lastPointerPosition)) pointerPositionInitialized = true;
        lastPointerActivityUtc = DateTime.UtcNow;
        if (controlsHidden) SetPlaybackChromeVisible(true);
    }
    private void ShowPlaybackChrome()
    {
        SetPlaybackChromeVisible(true);
    }
    private void SetPlaybackChromeVisible(bool visible)
    {
        controlsHidden = !visible;
        if (visible)
        {
            if (!isFullscreen)
            {
                TopBar.Visibility = Visibility.Visible;
                PlaylistSurface.Visibility = Visibility.Visible;
                TitleRow.Height = new GridLength(42);
                VideoFrame.SetValue(Grid.ColumnSpanProperty, 1);
            }
            else
            {
                TopBar.Visibility = Visibility.Collapsed;
                PlaylistSurface.Visibility = Visibility.Collapsed;
                VideoFrame.SetValue(Grid.ColumnSpanProperty, 2);
            }
            ControlSurface.Opacity = 1;
            ControlSurface.IsHitTestVisible = true;
            StageOverlay.Visibility = Visibility.Visible;
            Mouse.OverrideCursor = null;
        }
        else
        {
            TopBar.Visibility = Visibility.Collapsed;
            PlaylistSurface.Visibility = Visibility.Collapsed;
            VideoFrame.SetValue(Grid.ColumnSpanProperty, 2);
            ControlSurface.Opacity = 0;
            ControlSurface.IsHitTestVisible = false;
            StageOverlay.Visibility = Visibility.Collapsed;
            Mouse.OverrideCursor = Cursors.None;
        }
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
            TitleRow.Height = new GridLength(0);
            PlaylistSurface.Visibility = Visibility.Collapsed;
            VideoFrame.SetValue(Grid.ColumnSpanProperty, 2);
            WindowState = System.Windows.WindowState.Maximized;
        }
        else
        {
            TopBar.Visibility = Visibility.Visible;
            TitleRow.Height = new GridLength(42);
            PlaylistSurface.Visibility = Visibility.Visible;
            VideoFrame.SetValue(Grid.ColumnSpanProperty, 1);
            WindowState = System.Windows.WindowState.Normal;
        }
        ShowPlaybackChrome();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && isFullscreen) { SetFullscreen(false); e.Handled = true; }
        else if (e.Key == Key.F11 || (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)) { SetFullscreen(!isFullscreen); e.Handled = true; }
        else if (e.Key == Key.Space && !(Keyboard.FocusedElement is System.Windows.Controls.TextBox)) { Play_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Left) SeekToFraction(Seek.Value - 10_000_000d / Math.Max(1, GetDurationValue()));
        else if (e.Key == Key.Right) SeekToFraction(Seek.Value + 10_000_000d / Math.Max(1, GetDurationValue()));
        else if (e.Key == Key.M) Mute_Click(sender, e);
        else if (e.Key == Key.C) Subtitles_Click(sender, e);
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        lightTheme = !lightTheme;
        Root.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#F4F8F7" : "#121821"));
        TopBar.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#FFFFFF" : "#1A2936"));
        PlaylistSurface.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#FFFFFF" : "#1B2A37"));
        ControlSurface.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lightTheme ? "#FFFFFF" : "#1A2936"));
        Queue.Foreground = lightTheme ? new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#14213D")) : new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#D1E1E6"));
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
        updateCheckTimer.Stop();
        updateCancellation.Cancel();
        try { ReleaseMedia(); }
        catch { }
        mediaPlayer?.Dispose();
        libVlc?.Dispose();
    }
}
