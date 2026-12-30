using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NightDriveRadio;

public sealed record RadioTrack(string Title, string Source, bool IsStream = false);

/// <summary>
/// UI-thread transport for user-selected local recordings and expressly chosen direct HTTP(S) streams.
/// Adding/restoring sources is metadata-only. Explicit local playback uses the
/// shared-WASAPI DSP session; explicitly chosen streams remain on WPF MediaPlayer.
/// </summary>
public sealed class AudioController : IDisposable
{
    private const int MaxLocalFiles = 500;
    private const int MaxStations = 100;
    private const int MaxTitleLength = 120;
    private const int EqualizerBandCount = 10;

    private readonly List<RadioTrack> _tracks = new();
    private readonly IReadOnlyList<RadioTrack> _readOnlyTracks;
    private readonly Dispatcher _dispatcher;
    private readonly double[] _equalizerGains = new double[EqualizerBandCount];
    private MediaPlayer? _player;
    private LocalAudioSession? _local;
    private RadioTrack? _localTrack;
    private EventHandler? _localEndedHandler;
    private Action<string>? _localFailedHandler;
    private int _currentIndex = -1;
    private bool _playing;
    private bool _opened;
    private bool _disposed;
    private double _volume = 0.75;
    private bool _shuffle;
    private string _repeatMode = "off";
    private readonly List<RadioTrack> _shuffleOrder = new();
    private string _status = "Добавь музыку или свою радиостанцию";

    public AudioController()
    {
        _readOnlyTracks = _tracks.AsReadOnly();
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    public IReadOnlyList<RadioTrack> Tracks => _readOnlyTracks;
    public int CurrentIndex => _currentIndex;
    public RadioTrack? Current => _currentIndex >= 0 && _currentIndex < _tracks.Count
        ? _tracks[_currentIndex] : null;
    public bool IsPlaying => _playing;
    public string Status => _status;
    public event EventHandler? Changed;

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            if (_disposed || _shuffle == value) return;
            _shuffle = value;
            _shuffleOrder.Clear();
            Notify();
        }
    }

    public string RepeatMode
    {
        get => _repeatMode;
        set
        {
            var normalized = RadioSettings.NormalizeRepeatMode(value);
            if (_disposed || _repeatMode == normalized) return;
            _repeatMode = normalized;
            Notify();
        }
    }

    /// <summary>EQ and analysis belong only to an explicitly opened local DSP session.</summary>
    public bool EqAvailable => !_disposed && _local is not null;
    public double[] Spectrum => EqAvailable && _local is { } local ? local.Spectrum : [];
    public double Peak => EqAvailable && _local is { } local ? local.Peak : 0;

    public void SetEqualizerGains(double[] gains)
    {
        if (_disposed || gains is null || gains.Length != EqualizerBandCount) return;
        var normalized = new double[EqualizerBandCount];
        bool changed = false;
        for (int i = 0; i < EqualizerBandCount; i++)
        {
            double value = double.IsFinite(gains[i]) ? Math.Clamp(gains[i], -6.0, 6.0) : 0;
            normalized[i] = value;
            changed |= Math.Abs(value - _equalizerGains[i]) > 0.0001;
        }
        if (!changed) return;

        if (_local is { } local)
        {
            try { local.SetGains(normalized); }
            catch (Exception)
            {
                _status = "Не удалось применить эквалайзер";
                Notify();
                return;
            }
        }
        // Keep the requested settings for the next local track. Streams do not
        // feed or simulate the local DSP; changing gains never starts playback.
        Array.Copy(normalized, _equalizerGains, EqualizerBandCount);
        Notify();
    }

    public double Volume
    {
        get => _volume;
        set
        {
            if (_disposed || !double.IsFinite(value)) return;
            var next = Math.Clamp(value, 0, 1);
            if (next == _volume || (next > 0 && _volume > 0 && Math.Abs(next - _volume) < 0.0001)) return;
            _volume = next;
            if (_local is { } local) local.Volume = next;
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
            if (_local is { } local) return local.Position;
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
            if (_local is { } local) return local.Duration;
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
        _shuffle = settings.Shuffle;
        _repeatMode = RadioSettings.NormalizeRepeatMode(settings.RepeatMode);
        _shuffleOrder.Clear();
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
            _shuffleOrder.Clear();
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
        _shuffleOrder.Clear();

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
        => SelectCore(index, play, explicitSelection: true);

    private void SelectCore(int index, bool play, bool explicitSelection = false)
    {
        if (_disposed || index < 0 || index >= _tracks.Count) return;
        if (explicitSelection && index != _currentIndex) _shuffleOrder.Clear();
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

    // Manual navigation wraps independently of repeat mode; paused remains paused.
    // A station must be selected by name: neither shuffle nor sequential transport
    // silently connects to a different (or newly encountered) remote station.
    public void Next() => Navigate(+1, naturalEnd: false);
    public void Previous() => Navigate(-1, naturalEnd: false);

    private bool Navigate(int direction, bool naturalEnd)
    {
        if (_disposed || _tracks.Count == 0) return false;
        int target = -1;
        bool wrap = !naturalEnd || _repeatMode == "all";
        if (_shuffle)
        {
            if (_shuffleOrder.Count == 0) FillShuffle(anchorCurrent: true);
            int count = _shuffleOrder.Count;
            if (count == 0) return false;
            int position = Current is { IsStream: false } current
                ? _shuffleOrder.IndexOf(current) : -1;
            int next = position < 0 ? (direction < 0 ? count - 1 : 0) : position + direction;
            if (next < 0 || next >= count)
            {
                if (!wrap) return false;
                if (naturalEnd)
                {
                    FillShuffle(anchorCurrent: false);
                    next = 0;
                }
                else next = (next + count) % count;
            }
            target = _tracks.IndexOf(_shuffleOrder[next]);
        }
        else
        {
            for (int step = 1; step <= _tracks.Count; step++)
            {
                int next = _currentIndex < 0 && direction < 0
                    ? _tracks.Count - step : _currentIndex + direction * step;
                if (next < 0 || next >= _tracks.Count)
                {
                    if (!wrap) break;
                    next = (next % _tracks.Count + _tracks.Count) % _tracks.Count;
                }
                if (!_tracks[next].IsStream) { target = next; break; }
            }
        }
        if (target < 0) return false;
        SelectCore(target, naturalEnd || _playing);
        return true;
    }

    private void FillShuffle(bool anchorCurrent)
    {
        _shuffleOrder.Clear();
        foreach (var track in _tracks)
            if (!track.IsStream) _shuffleOrder.Add(track);
        // Fisher-Yates: a real random permutation, each local track once per cycle.
        for (int i = _shuffleOrder.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (_shuffleOrder[i], _shuffleOrder[j]) = (_shuffleOrder[j], _shuffleOrder[i]);
        }
        if (Current is not { IsStream: false } current || _shuffleOrder.Count < 2) return;
        int currentPosition = _shuffleOrder.IndexOf(current);
        if (anchorCurrent && currentPosition > 0)
            (_shuffleOrder[0], _shuffleOrder[currentPosition]) = (_shuffleOrder[currentPosition], _shuffleOrder[0]);
        else if (!anchorCurrent && currentPosition == 0)
        {
            int replacement = Random.Shared.Next(1, _shuffleOrder.Count);
            (_shuffleOrder[0], _shuffleOrder[replacement]) = (_shuffleOrder[replacement], _shuffleOrder[0]);
        }
    }

    public void Seek(double fraction)
    {
        if (_disposed || !double.IsFinite(fraction) || Current?.IsStream != false ||
            _local is not { } local || local.Duration <= TimeSpan.Zero)
            return; // A live stream never becomes an artificial timeline.

        try
        {
            local.Seek(Math.Clamp(fraction, 0, 1));
            _playing = local.IsPlaying;
            _status = _playing ? "Воспроизведение" : "Пауза";
        }
        catch (Exception)
        {
            ReleasePlayer();
            _status = "Не удалось изменить позицию локальной записи";
        }
        Notify();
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

        if (!track.IsStream)
        {
            PlayLocal(track);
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

        try
        {
            // New WPF player per stream isolates late events from a previous track.
            // Set app volume before Open/Play; no DSP or fake analyzer is attached.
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

    private void PlayLocal(RadioTrack track)
    {
        try
        {
            if (_local is null)
            {
                // Inert restoring/browsing never reaches this check. A selected
                // local path is decoded only after an explicit play action (or the
                // existing natural-end playlist advance).
                if (!TryLocalFile(track.Source, out string path))
                {
                    _status = "Файл больше не доступен";
                    Notify();
                    return;
                }

                // Construction initializes an idle native output with the current
                // app gain, including true zero. No automatic WPF fallback can
                // bypass DSP or surprise the user after a native failure.
                var local = new LocalAudioSession(path, _volume, _equalizerGains);
                _local = local;
                _localTrack = track;
                _opened = true;

                _localEndedHandler = (sender, _) =>
                {
                    if (ReferenceEquals(sender, local))
                        DispatchLocal(() => OnLocalEnded(local));
                };
                _localFailedHandler = message => DispatchLocal(() => OnLocalFailed(local, message));
                local.Ended += _localEndedHandler;
                local.Failed += _localFailedHandler;
            }

            // Preserve playback intent until the exact session's terminal
            // notification arrives, including natural EOF of a very short track.
            _playing = true;
            var selected = _local!;
            selected.Play();
            _status = selected.IsPlaying ? NowPlaying(track) : "Ожидание результата локального источника…";
        }
        catch (Exception ex)
        {
            // Some decoder/audio-device exceptions are not WPF exception types.
            // The type alone is safe to show; raw messages may contain file paths.
            ReleasePlayer();
            _status = $"Не удалось открыть локальный звук ({ex.GetType().Name})";
        }
        Notify();
    }

    private bool IsActiveLocal(LocalAudioSession session) => !_disposed
        && ReferenceEquals(session, _local) && ReferenceEquals(Current, _localTrack);

    private void DispatchLocal(Action callback)
    {
        // The backend posts notifications on its captured caller context when it
        // exists. Still explicitly enforce the controller's WPF dispatcher.
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        if (_dispatcher.CheckAccess())
        {
            callback();
            return;
        }

        try { _dispatcher.BeginInvoke(DispatcherPriority.Normal, callback); }
        catch (InvalidOperationException) { }
    }

    private void OnLocalEnded(LocalAudioSession session)
    {
        // A queued notification from a removed/replaced/restarted session must
        // never alter the current source, even if its queue index was reused.
        if (!IsActiveLocal(session) || session.IsPlaying) return;
        // Only a successful, non-empty local recording can loop/advance.
        if (_playing && session.Duration > TimeSpan.Zero)
        {
            if (_repeatMode == "one")
            {
                PlaySelected();
                return;
            }
            if (Navigate(+1, naturalEnd: true)) return;
        }
        ReleasePlayer();
        _status = "Воспроизведение завершено";
        Notify();
    }

    private void OnLocalFailed(LocalAudioSession session, string message)
    {
        if (!IsActiveLocal(session) || session.IsPlaying) return;
        ReleasePlayer();
        _status = string.IsNullOrWhiteSpace(message)
            ? "Не удалось воспроизвести локальную запись"
            : message; // LocalAudioSession emits only sanitized diagnostics.
        Notify();
    }
    public void Pause()
    {
        if (_disposed || !_playing) return;
        _playing = false;
        if (_local is { } local)
        {
            try { local.Pause(); }
            catch (Exception)
            {
                ReleasePlayer();
                _status = "Не удалось приостановить локальную запись";
                Notify();
                return;
            }
            _status = "Пауза";
            Notify();
            return;
        }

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
        // Streams are explicitly chosen, never auto-reconnected or advanced on EOF.
        ReleasePlayer();
        _status = "Эфир завершён";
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
        var oldLocal = _local;
        var endedHandler = _localEndedHandler;
        var failedHandler = _localFailedHandler;
        _player = null;
        _local = null;
        _localTrack = null;
        _localEndedHandler = null;
        _localFailedHandler = null;
        _opened = false;
        _playing = false;

        // Unpublish identity before disposing. Never let a callback arriving
        // during device teardown select another track or mutate a new session.
        if (oldLocal is not null)
        {
            if (endedHandler is not null) oldLocal.Ended -= endedHandler;
            if (failedHandler is not null) oldLocal.Failed -= failedHandler;
            try { oldLocal.Dispose(); }
            catch (Exception) { }
        }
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
