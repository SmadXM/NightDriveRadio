using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private const int MaxLocalFiles = 500;
    private const int MaxStations = 100;
    private const int MaxTitleLength = 120;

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

    /// <summary>
    /// Restore playlist metadata, including unavailable local files, without probing
    /// media paths or opening any player. A later explicit playback checks availability.
    /// </summary>
    public void RestorePlaylist(RadioSettings settings)
    {
        if (_disposed || settings is null) return;

        var local = new List<RadioTrack>();
        var stations = new List<RadioTrack>();
        var localByPath = new Dictionary<string, RadioTrack>(StringComparer.OrdinalIgnoreCase);
        var stationsByUrl = new Dictionary<string, RadioTrack>(StringComparer.Ordinal);

        foreach (var rawPath in settings.LocalFiles ?? new List<string>())
        {
            if (local.Count >= MaxLocalFiles) break;
            if (!RadioSettings.TryNormalizeLocalFile(rawPath, out var path)) continue;
            var track = new RadioTrack(LocalTitle(path), path);
            if (!localByPath.TryAdd(path, track)) continue;
            local.Add(track);
        }

        foreach (var station in settings.Stations ?? new List<StationSetting>())
        {
            if (stations.Count >= MaxStations) break;
            if (station is null || !RadioSettings.TryNormalizeStationUrl(station.Url, out var url))
                continue;
            var uri = new Uri(url, UriKind.Absolute);
            var track = new RadioTrack(StationTitle(station.Title, uri.Host), url, true);
            if (!stationsByUrl.TryAdd(url, track)) continue;
            stations.Add(track);
        }

        var restored = new List<RadioTrack>(local.Count + stations.Count);

        // Only sources already validated in the two source lists can enter the queue.
        // Removal from these lookup dictionaries both resolves aliases and deduplicates
        // repeated queue entries, without changing the saved original spelling.
        foreach (var source in settings.QueueOrder ?? new List<string>())
        {
            if (localByPath.Count == 0 && stationsByUrl.Count == 0) break;
            if (RadioSettings.TryNormalizeLocalFile(source, out var path))
            {
                if (localByPath.Remove(path, out var track)) restored.Add(track);
            }
            else if (RadioSettings.TryNormalizeStationUrl(source, out var url))
            {
                if (stationsByUrl.Remove(url, out var track)) restored.Add(track);
            }
        }

        // Old settings omitted order; partially specified order should never drop
        // valid entries. Append each omitted source in its original list order.
        foreach (var track in local)
            if (localByPath.Remove(track.Source)) restored.Add(track);
        foreach (var track in stations)
            if (stationsByUrl.Remove(track.Source)) restored.Add(track);

        ReleasePlayer();
        _tracks.Clear();
        _tracks.AddRange(restored);
        _currentIndex = _tracks.Count == 0 ? -1 : 0;
        _status = _tracks.Count == 0
            ? "Добавь музыку или свою радиостанцию"
            : $"Плейлист восстановлен: {_tracks.Count} · нажми Play";
        Notify();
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
            if (known.Count >= MaxLocalFiles || !TryLocalFile(candidate, out string path))
            {
                skipped++;
                continue;
            }

            if (!known.Add(path))
            {
                skipped++;
                continue;
            }

            _tracks.Add(new RadioTrack(LocalTitle(path), path));
            added++;
        }

        // Selecting a first track for UI readback must not start a player.
        if (_currentIndex < 0 && _tracks.Count > 0) _currentIndex = 0;

        if (!_playing)
            _status = added > 0
                ? $"Добавлено: {added}" + (skipped > 0 ? $" · пропущено: {skipped}" : "")
                : known.Count >= MaxLocalFiles ? "Лимит локальных файлов: 500"
                : "Новых доступных файлов нет";
        Notify();
    }

    /// <summary>Registers a direct HTTP(S) stream URL without making a network request.</summary>
    public bool AddStream(string title, string url)
    {
        if (_disposed) return false;
        if (!RadioSettings.TryNormalizeStationUrl(url, out string source))
        {
            _status = "Укажи прямую ссылку HTTP или HTTPS без данных входа";
            Notify();
            return false;
        }
        int count = 0;
        foreach (var existing in _tracks)
        {
            if (!existing.IsStream) continue;
            count++;
            if (string.Equals(existing.Source, source, StringComparison.Ordinal))
            {
                if (!_playing) _status = "Эта станция уже добавлена";
                Notify();
                return false;
            }
        }
        if (count >= MaxStations)
        {
            if (!_playing) _status = "Лимит радиостанций: 100";
            Notify();
            return false;
        }

        var uri = new Uri(source, UriKind.Absolute);
        _tracks.Add(new RadioTrack(StationTitle(title, uri.Host), source, true));
        if (_currentIndex < 0) _currentIndex = 0;
        if (!_playing) _status = "Станция добавлена · нажми Play для подключения";
        Notify();
        return true;
    }

    /// <summary>Remove playlist metadata only; never delete or otherwise change the source file.</summary>
    public bool RemoveAt(int index)
    {
        if (_disposed || index < 0 || index >= _tracks.Count) return false;
        bool removingCurrent = index == _currentIndex;
        if (removingCurrent) ReleasePlayer();
        _tracks.RemoveAt(index);

        if (_tracks.Count == 0)
        {
            _currentIndex = -1;
            _status = "Плейлист пуст · добавь музыку";
        }
        else if (removingCurrent)
        {
            _currentIndex = Math.Min(index, _tracks.Count - 1);
            _status = "Готово к воспроизведению";
        }
        else if (index < _currentIndex)
        {
            _currentIndex--;
        }

        Notify();
        return true;
    }

    /// <summary>Move a source to its final playlist index without reopening or interrupting playback.</summary>
    public bool Move(int from, int to)
    {
        if (_disposed || from < 0 || to < 0 || from >= _tracks.Count || to >= _tracks.Count ||
            from == to) return false;

        var track = _tracks[from];
        _tracks.RemoveAt(from);
        _tracks.Insert(to, track);

        // Index changes only; the active RadioTrack and MediaPlayer stay associated
        // with each other, even when moving the currently playing or paused track.
        if (_currentIndex == from) _currentIndex = to;
        else if (from < _currentIndex && to >= _currentIndex) _currentIndex--;
        else if (from > _currentIndex && to <= _currentIndex) _currentIndex++;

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

    private static string LocalTitle(string path)
    {
        string title = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(title) ? Path.GetFileName(path) : title;
    }

    private static string StationTitle(string? title, string fallback)
    {
        var name = string.IsNullOrWhiteSpace(title)
            ? fallback : new string(title.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(name)) name = fallback;
        if (name.Length > MaxTitleLength)
        {
            name = name[..MaxTitleLength];
            if (char.IsHighSurrogate(name[^1])) name = name[..^1];
        }
        return name;
    }

    // Only explicit AddFiles and PlaySelected call this I/O validation.
    // RestorePlaylist deliberately uses the syntactic normalizer directly instead.
    private static bool TryLocalFile(string? candidate, out string normalized)
    {
        normalized = "";
        if (!RadioSettings.TryNormalizeLocalFile(candidate, out var path)) return false;
        try
        {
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

