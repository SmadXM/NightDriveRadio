using System.Diagnostics;
using System.IO;
using System.Windows.Media;

namespace NightDriveRadio;

/// <summary>Two optional local environmental loops, independent from the radio
/// player's music. Nothing is opened or played before explicit Enable.</summary>
public sealed class AmbienceController : IDisposable
{
    private readonly LoopTrack _rain = new("rain.wav", .46);
    private readonly LoopTrack _traffic = new("traffic.wav", .20);
    private bool _enabled, _disposed;

    public bool Enabled
    {
        get => _enabled && !_disposed;
        set
        {
            if (_disposed || _enabled == value) return;
            _enabled = value;
            _rain.Request(value);
            _traffic.Request(value);
        }
    }

    public double RainVolume
    {
        get => _rain.Volume;
        set { if (!_disposed) _rain.Volume = value; }
    }

    public double TrafficVolume
    {
        get => _traffic.Volume;
        set { if (!_disposed) _traffic.Volume = value; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;
        _rain.Dispose();
        _traffic.Dispose();
    }

    private sealed class LoopTrack : IDisposable
    {
        private readonly string _name;
        private MediaPlayer? _player;
        private double _volume;
        private bool _requested, _ready, _failed, _disposed;

        public LoopTrack(string name, double volume)
        {
            _name = name;
            _volume = volume;
            // Do not even allocate/open a media source before it is wanted.
            // Each activation owns a fresh player so a stale asynchronous
            // callback from an earlier, closed source cannot start playback.
        }

        public double Volume
        {
            get => _volume;
            set
            {
                if (_disposed) return;
                double next = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
                if (_volume == next) return;
                _volume = next;
                SyncPlayback();
            }
        }

        private bool WantsPlayback => !_disposed && _requested && _volume > 0;

        public void Request(bool enabled)
        {
            if (_disposed || _requested == enabled) return;
            _requested = enabled;
            // A deliberate off/on is allowed to retry an earlier local-media
            // failure. Ordinary gain changes never produce a retry storm.
            if (enabled) _failed = false;
            SyncPlayback();
        }

        private void SyncPlayback()
        {
            if (!WantsPlayback)
            {
                // In a dry/winter scene the UI sets rain gain to exactly
                // zero. Muting AND closing releases decoding resources. A
                // later positive gain opens only if the global user switch
                // is still enabled. The same behavior applies to traffic.
                ReleasePlayer();
                return;
            }

            if (_failed) return;
            if (_player is { } current)
            {
                // Already playing or still opening: just update the scalar.
                // Never reset the loop or reopen while moving a slider.
                if (_ready)
                {
                    try { current.Volume = _volume; }
                    catch (Exception ex) { Fail(current, ex); }
                }
                return;
            }

            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "assets", _name);
                if (!File.Exists(path))
                {
                    Fail(null, new FileNotFoundException("Missing ambience asset.", path));
                    return;
                }

                var candidate = new MediaPlayer();
                _player = candidate;
                _ready = false;
                candidate.Volume = 0;
                candidate.MediaOpened += OnOpened;
                candidate.MediaEnded += OnEnded;
                candidate.MediaFailed += OnFailed;
                // WPF opens and decodes media asynchronously. We never
                // change global system audio or start another process.
                candidate.Open(new Uri(path, UriKind.Absolute));
            }
            catch (Exception ex)
            {
                Fail(_player, ex);
            }
        }

        private bool Owns(object? sender, out MediaPlayer player)
        {
            if (!_disposed && sender is MediaPlayer media && ReferenceEquals(media, _player))
            {
                player = media;
                return true;
            }
            player = null!;
            return false;
        }

        private void OnOpened(object? sender, EventArgs args)
        {
            if (!Owns(sender, out var current)) return;
            if (!WantsPlayback)
            {
                ReleasePlayer();
                return;
            }
            _ready = true;
            _failed = false;
            Start(current);
        }

        private void OnEnded(object? sender, EventArgs args)
        {
            // The waveform is crossfaded into a loop; WPF media scheduling
            // may still add a short device-dependent gap at the boundary.
            if (Owns(sender, out var current) && WantsPlayback && _ready && !_failed)
                Start(current);
        }

        private void Start(MediaPlayer current)
        {
            if (!ReferenceEquals(current, _player) || !WantsPlayback || !_ready || _failed) return;
            try
            {
                current.Position = TimeSpan.Zero;
                current.Volume = _volume;
                current.Play();
            }
            catch (Exception ex)
            {
                Fail(current, ex);
            }
        }

        private void OnFailed(object? sender, System.Windows.Media.ExceptionEventArgs args)
        {
            if (Owns(sender, out var current)) Fail(current, args.ErrorException);
        }

        private void Fail(MediaPlayer? source, Exception? error)
        {
            if (_disposed || (source is not null && !ReferenceEquals(source, _player))) return;
            _failed = true;
            // Background diagnostics only. A missing optional ambience file
            // must never block the local music player or show a modal dialog.
            Trace.TraceWarning("NightDriveRadio ambience '{0}': {1}", _name,
                error?.Message ?? "Media decoder error.");
            ReleasePlayer();
        }

        private void ReleasePlayer()
        {
            var old = _player;
            bool wasReady = _ready;
            // Invalidate ownership before calling into the media object:
            // a delayed MediaOpened/MediaEnded event must be ignored.
            _player = null;
            _ready = false;
            if (old is null) return;
            old.MediaOpened -= OnOpened;
            old.MediaEnded -= OnEnded;
            old.MediaFailed -= OnFailed;
            try { old.Volume = 0; } catch { }
            if (wasReady)
            {
                try { old.Stop(); } catch { }
            }
            try { old.Close(); } catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _requested = false;
            _disposed = true;
            ReleasePlayer();
        }
    }
}
