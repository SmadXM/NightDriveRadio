using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace NightDriveRadio;

public sealed record RadioTrack(string Title, string Source, bool IsStream = false);

/// <summary>
/// UI-thread transport for user-selected local recordings and expressly chosen direct HTTP(S) streams.
/// Adding/restoring sources is metadata-only: a MediaPlayer is opened only on explicit playback.
/// </summary>
public sealed class AudioController : IDisposable
{
    private readonly List<RadioTrack> _tracks = new();
    private readonly IReadOnlyList<RadioTrack> _readOnlyTracks;
    private MediaPlayer? _player;
    private int _currentIndex = -1;
    private bool _playing;
    private bool _opened;
    private bool _disposed;
    private double _volume = 0.75;
    private string _status = "Добавь музыку или свою радиостанцию";

    public AudioController() => _readOnlyTracks = _tracks.AsReadOnly();

    public IReadOnlyList<RadioTrack> Tracks => _readOnlyTracks;
    public int CurrentIndex => _currentIndex;
    public RadioTrack? Current => _currentIndex >= 0 && _currentIndex < _tracks.Count
        ? _tracks[_currentIndex] : null;
    public bool IsPlaying => _playing;
    public string Status => _status;
    public event EventHandler? Changed;

    public double Volume
    {
        get => _volume;
        set
        {
            if (_disposed || !double.IsFinite(value)) return;
            var next = Math.Clamp(value, 0, 1);
            if (Math.Abs(next - _volume) < 0.0001) return;
            _volume = next;
            if (_player is { } p)
            {
                try { p.Volume = next; }
                catch (InvalidOperationException) { }
            }
            Notify();
        }
    }

    public TimeSpan Position
    {
        get
        {
            if (!_opened || _player is not { } p) return TimeSpan.Zero;
            try
            {
                var value = p.Position;
                return value < TimeSpan.Zero ? TimeSpan.Zero : value;
            }
            catch (InvalidOperationException) { return TimeSpan.Zero; }
        }
    }

    public TimeSpan Duration
    {
        get
        {
            if (!_opened || _player is not { } p) return TimeSpan.Zero;
            try
            {
                var natural = p.NaturalDuration;
                return natural.HasTimeSpan && natural.TimeSpan > TimeSpan.Zero
                    ? natural.TimeSpan : TimeSpan.Zero;
            }
            catch (InvalidOperationException) { return TimeSpan.Zero; }
        }
    }

    /// <summary>Add files explicitly selected by the user. Skips inaccessible or duplicate paths.</summary>
    public void AddFiles(IEnumerable<string> files)
    {
        if (_disposed || files is null) return;
        int added = 0, skipped = 0;
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in _tracks)
            if (!existing.IsStream) known.Add(existing.Source);

        foreach (var candidate in files)
        {
            if (!TryLocalFile(candidate, out string path))
            {
                skipped++;
                continue;
            }

            if (!known.Add(path))
            {
                skipped++;
                continue;
            }

            string title = Path.GetFileNameWithoutExtension(path);
            _tracks.Add(new RadioTrack(string.IsNullOrWhiteSpace(title) ? Path.GetFileName(path) : title, path));
            added++;
        }

        // Selecting a first track for UI readback must not start a player.
        if (_currentIndex < 0 && _tracks.Count > 0) _currentIndex = 0;

        if (!_playing)
            _status = added > 0
                ? $"Добавлено: {added}" + (skipped > 0 ? $" · пропущено: {skipped}" : "")
                : "Новых доступных файлов нет";
        Notify();
    }

    /// <summary>Registers a direct HTTP(S) stream URL without making a network request.</summary>
    public bool AddStream(string title, string url)
    {
        if (_disposed) return false;
        if (string.IsNullOrWhiteSpace(url) || url.Length > 8192
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            _status = "Укажи прямую ссылку HTTP или HTTPS без данных входа";
            Notify();
            return false;
        }

        string source = uri.AbsoluteUri;
        foreach (var existing in _tracks)
        {
            if (existing.IsStream && string.Equals(existing.Source, source, StringComparison.Ordinal))
            {
                if (!_playing) _status = "Эта станция уже добавлена";
                Notify();
                return false;
            }
        }

        string name = string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim();
        if (name.Length > 180) name = name[..180];
        _tracks.Add(new RadioTrack(name, source, true));
        if (_currentIndex < 0) _currentIndex = 0;
        if (!_playing) _status = "Станция добавлена · нажми Play для подключения";
        Notify();
        return true;
    }

    /// <summary>Selects a playlist row. play:false is inert even for remote streams.</summary>
    public void Select(int index, bool play = true)
    {
        if (_disposed || index < 0 || index >= _tracks.Count) return;
        if (index != _currentIndex)
        {
            ReleasePlayer();
            _currentIndex = index;
        }

        if (play)
            PlaySelected();
        else if (_playing)
            Pause();
        else
        {
            _status = "Готово к воспроизведению";
            Notify();
        }
    }

    public void Toggle()
    {
        if (_disposed) return;
        if (_playing)
        {
            Pause();
            return;
        }

        if (_currentIndex < 0 && _tracks.Count > 0) _currentIndex = 0;
        PlaySelected();
    }

    // Manual next/previous cycle through the list; paused remains paused.
    public void Next()
    {
        if (_disposed || _tracks.Count == 0) return;
        Select((_currentIndex + 1 + _tracks.Count) % _tracks.Count, _playing);
    }

    public void Previous()
    {
        if (_disposed || _tracks.Count == 0) return;
        int previous = _currentIndex < 0 ? _tracks.Count - 1
            : (_currentIndex - 1 + _tracks.Count) % _tracks.Count;
        Select(previous, _playing);
    }

    public void Seek(double fraction)
    {
        if (_disposed || !double.IsFinite(fraction) || _player is not { } p || !_opened) return;
        // A live station is not a timeline, even if a decoder happens to report an estimate.
        if (Current?.IsStream != false) return;
        var duration = Duration;
        if (duration <= TimeSpan.Zero) return;
        try
        {
            p.Position = TimeSpan.FromTicks((long)(duration.Ticks * Math.Clamp(fraction, 0, 1)));
            Notify();
        }
        catch (InvalidOperationException) { }
        catch (ArgumentException) { }
    }

    private void PlaySelected()
    {
        var track = Current;
        if (track is null)
        {
            _status = "Сначала добавь музыку";
            Notify();
            return;
        }

        if (_player is { } active)
        {
            try
            {
                _playing = true;
                active.Play();
                _status = _opened ? NowPlaying(track) : Opening(track);
            }
            catch (Exception ex) when (IsPlaybackFailure(ex))
            {
                ReleasePlayer();
                _status = "Не удалось продолжить воспроизведение";
            }
            Notify();
            return;
        }

        if (!track.IsStream && !TryLocalFile(track.Source, out _))
        {
            _status = "Файл больше не доступен";
            Notify();
            return;
        }

        try
        {
            // New player per source isolates late events from a previous track.
            var player = new MediaPlayer { Volume = _volume };
            _player = player;
            _opened = false;
            _playing = true;
            player.MediaOpened += OnMediaOpened;
            player.MediaEnded += OnMediaEnded;
            player.MediaFailed += OnMediaFailed;
            player.BufferingStarted += OnBufferingStarted;
            player.BufferingEnded += OnBufferingEnded;
            _status = Opening(track);
            player.Open(new Uri(track.Source, UriKind.Absolute));
            player.Play();
        }
        catch (Exception ex) when (IsPlaybackFailure(ex))
        {
            ReleasePlayer();
            _status = "Не удалось открыть источник";
        }
        Notify();
    }

    private void Pause()
    {
        _playing = false;
        if (_player is { } p)
        {
            try { p.Pause(); }
            catch (Exception ex) when (IsPlaybackFailure(ex))
            {
                ReleasePlayer();
            }
        }
        _status = "Пауза";
        Notify();
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        if (!IsActiveSender(sender) || Current is not { } track || _player is not { } p) return;
        _opened = true;
        try
        {
            if (_playing)
            {
                p.Play();
                _status = NowPlaying(track);
            }
            else
            {
                p.Pause();
                _status = "Пауза";
            }
        }
        catch (Exception ex) when (IsPlaybackFailure(ex))
        {
            ReleasePlayer();
            _status = "Источник открыт, но воспроизведение не удалось";
        }
        Notify();
    }

    private void OnMediaFailed(object? sender, ExceptionEventArgs e)
    {
        if (!IsActiveSender(sender)) return;
        bool stream = Current?.IsStream == true;
        ReleasePlayer();
        _status = stream
            ? "Станция недоступна · проверь прямую ссылку и подключение"
            : "Не удалось воспроизвести файл · возможно, формат не поддерживается";
        Notify();
    }

    private void OnMediaEnded(object? sender, EventArgs e)
    {
        if (!IsActiveSender(sender)) return;
        if (_playing && _currentIndex + 1 < _tracks.Count)
        {
            Select(_currentIndex + 1, true);
            return;
        }
        ReleasePlayer();
        _status = "Воспроизведение завершено";
        Notify();
    }

    private void OnBufferingStarted(object? sender, EventArgs e)
    {
        if (!IsActiveSender(sender) || !_playing) return;
        _status = "Буферизация…";
        Notify();
    }

    private void OnBufferingEnded(object? sender, EventArgs e)
    {
        if (!IsActiveSender(sender) || !_playing || Current is not { } track) return;
        _status = _opened ? NowPlaying(track) : Opening(track);
        Notify();
    }

    private bool IsActiveSender(object? sender) => !_disposed && _player is not null
        && ReferenceEquals(sender, _player);

    private void ReleasePlayer()
    {
        var old = _player;
        _player = null;
        _opened = false;
        _playing = false;
        if (old is null) return;

        old.MediaOpened -= OnMediaOpened;
        old.MediaEnded -= OnMediaEnded;
        old.MediaFailed -= OnMediaFailed;
        old.BufferingStarted -= OnBufferingStarted;
        old.BufferingEnded -= OnBufferingEnded;
        try { old.Close(); }
        catch (Exception ex) when (IsPlaybackFailure(ex)) { }
    }

    private static bool TryLocalFile(string? candidate, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        try
        {
            if (!Path.IsPathFullyQualified(candidate)) return false;
            var path = Path.GetFullPath(candidate);
            // Do not probe a UNC/network path while restoring local playlists.
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':'
                || (path[2] != '\\' && path[2] != '/')) return false;
            if (!File.Exists(path)) return false;
            normalized = path;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static string Opening(RadioTrack track) => track.IsStream
        ? "Подключение к станции…" : "Открытие файла…";
    private static string NowPlaying(RadioTrack track) => track.IsStream
        ? "Станция в эфире" : "Воспроизведение";

    private static bool IsPlaybackFailure(Exception ex) => ex is InvalidOperationException
        or ArgumentException or UriFormatException or IOException or UnauthorizedAccessException
        or NotSupportedException or System.Runtime.InteropServices.COMException;

    private void Notify()
    {
        if (!_disposed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        ReleasePlayer();
        _disposed = true;
        Changed = null;
    }
}

