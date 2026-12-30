using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NightDriveRadio;

/// <summary>One local, silent decoder at most. The owning window decides when its
/// scene is on-screen; suspended/compact/preview windows have no open decoder.</summary>
internal sealed class VideoBackdrop : Grid, IDisposable
{
    internal enum PlaybackState { Suspended, Missing, Loading, Playing, Failed }

    private MediaElement? _media;
    private readonly DispatcherTimer _openingTimeout;
    private string? _scene, _explicitLocalVideo;
    private bool _disposed;
    public PlaybackState State { get; private set; } = PlaybackState.Suspended;
    public bool IsPlaying => State == PlaybackState.Playing;
    // Diagnostic readbacks for an isolated, silent decoder witness.
    internal bool DecoderOpen => _media is not null;
    internal int LoopCount { get; private set; }
    internal bool Silent => _media is null || (_media.IsMuted && _media.Volume == 0);
    internal TimeSpan Position => IsPlaying ? _media?.Position ?? TimeSpan.Zero : TimeSpan.Zero;
    public event Action? StateChanged;

    public VideoBackdrop()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        _openingTimeout = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(8)
        };
        _openingTimeout.Tick += (_, _) =>
        {
            _openingTimeout.Stop();
            if (State == PlaybackState.Loading) Fail();
        };
    }

    private static Uri? SourceFor(string scene, string? explicitLocalVideo)
    {
        // An explicitly chosen MP4 takes priority only for this session. Station
        // addresses and music library paths never reach the backdrop decoder.
        try
        {
            string full;
            if (explicitLocalVideo is not null)
            {
                if (!Path.IsPathFullyQualified(explicitLocalVideo)) return null;
                full = Path.GetFullPath(explicitLocalVideo);
                if (!string.Equals(Path.GetExtension(full), ".mp4", StringComparison.OrdinalIgnoreCase)) return null;
            }
            else
            {
                string? filename = scene switch
                {
                    "rain-city" => "drive-rain.mp4",
                    "dry-ring" => "drive-dry.mp4",
                    "snow-quarter" => "drive-snow.mp4",
                    _ => null
                };
                if (filename is null) return null;
                full = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "assets", filename));
            }
            string? root = Path.GetPathRoot(full);
            // Reject UNC/device paths, alternate streams, mapped network drives
            // and every reparse-point ancestor (including junctions/symlinks).
            if (root is null || root.Length != 3 || root[1] != ':' || full.IndexOf(':', 2) >= 0 ||
                new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)) return null;
            var uri = new Uri(full, UriKind.Absolute);
            if (!uri.IsFile || uri.IsUnc || !File.Exists(full)) return null;
            for (string? item = full; item is not null; item = Path.GetDirectoryName(item))
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) return null;
            return uri;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    public void UpdateScene(string scene, bool active, string? explicitLocalVideo = null)
    {
        if (_disposed) return;
        if (!active)
        {
            _scene = null; _explicitLocalVideo = null;
            CloseDecoder();
            SetState(PlaybackState.Suspended);
            return;
        }

        // Do not repeatedly retry a missing or incompatible clip while the
        // ordinary 250-ms transport refresh is happening. Choosing a different
        // scene or toggling motion back on will perform a fresh attempt.
        if (string.Equals(_scene, scene, StringComparison.Ordinal) &&
            string.Equals(_explicitLocalVideo, explicitLocalVideo, StringComparison.OrdinalIgnoreCase)) return;
        _scene = scene; _explicitLocalVideo = explicitLocalVideo;
        CloseDecoder();
        Uri? source = SourceFor(scene, explicitLocalVideo);
        if (source is null)
        {
            SetState(PlaybackState.Missing);
            return;
        }

        try
        {
            var media = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Close,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ScrubbingEnabled = false,
                // Both protections are set BEFORE Source is assigned. These
                // apply to this private decoder, never to Windows audio.
                Volume = 0,
                IsMuted = true,
                Opacity = 0,
                IsHitTestVisible = false
            };
            _media = media;
            media.MediaOpened += OnOpened;
            media.MediaEnded += OnEnded;
            media.MediaFailed += OnFailed;
            Children.Add(media);
            SetState(PlaybackState.Loading);
            _openingTimeout.Start();
            media.Source = source;
            media.Play();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or
            ArgumentException or IOException)
        {
            Fail();
        }
    }

    private void OnOpened(object sender, RoutedEventArgs e)
    {
        if (_disposed || sender is not MediaElement m || m != _media) return;
        _openingTimeout.Stop();
        if (!m.HasVideo || m.NaturalVideoWidth <= 0 || m.NaturalVideoHeight <= 0)
        {
            Fail();
            return;
        }

        try
        {
            m.Volume = 0;
            m.IsMuted = true;
            m.Play();
            m.Opacity = 1;
            SetState(PlaybackState.Playing);
        }
        catch (InvalidOperationException) { Fail(); }
    }

    private void OnEnded(object sender, RoutedEventArgs e)
    {
        if (_disposed || sender is not MediaElement m || m != _media) return;
        try
        {
            m.Position = TimeSpan.Zero;
            LoopCount++;
            m.Volume = 0;
            m.IsMuted = true;
            m.Play();
        }
        catch (InvalidOperationException) { Fail(); }
    }

    private void OnFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (!_disposed && ReferenceEquals(sender, _media)) Fail();
    }

    private void Fail()
    {
        CloseDecoder();
        SetState(PlaybackState.Failed);
    }

    private void CloseDecoder()
    {
        _openingTimeout.Stop();
        LoopCount=0;
        if (_media is not { } m) return;
        _media = null;
        m.MediaOpened -= OnOpened;
        m.MediaEnded -= OnEnded;
        m.MediaFailed -= OnFailed;
        try { m.Close(); }
        catch (InvalidOperationException) { /* Already closed or unloaded. */ }
        m.Source = null;
        Children.Remove(m);
    }

    private void SetState(PlaybackState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseDecoder();
        _scene = null; _explicitLocalVideo = null;
        StateChanged = null;
        State = PlaybackState.Suspended;
    }
}
