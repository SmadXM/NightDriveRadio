using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace NightDriveRadio;

/// <summary>
/// One explicitly selected local recording. Native playback resources are owned
/// by a private MTA control thread; the WASAPI render callback only pulls samples.
/// Construction opens/initializes the selected local source but never calls Play.
/// </summary>
public sealed class LocalAudioSession : IDisposable
{
    private readonly BlockingCollection<Action> _commands = new();
    private readonly object _commandGate = new();
    private readonly object _decoderGate = new();
    private readonly Thread _worker;
    private readonly SynchronizationContext? _callbackContext;
    private TaskCompletionSource<bool>? _disposeCompletion;
    private volatile bool _disposeRequested;
    private volatile bool _playing;
    private bool _ended;

    // Control-thread-owned except for decoder/DSP access, which is protected by
    // _decoderGate. No control method holds that gate while joining a render thread.
    private AudioFileReader? _reader;
    private LocalDsp? _dsp;
    private WasapiPlayer? _output;
    private EventHandler<StoppedEventArgs>? _outputHandler;
    private SessionSampleProvider? _outputProvider;
    private long _outputGeneration;
    private long _notificationEpoch;
    private double _volume;
    private long _positionTicks, _durationTicks;

    public LocalAudioSession(string localPath, double volume, double[] gains)
    {
        string path = NormalizeSelectedPath(localPath);
        _volume = double.IsFinite(volume) ? Math.Clamp(volume, 0, 1) : 0;
        ArgumentNullException.ThrowIfNull(gains);
        var gainSnapshot = (double[])gains.Clone();
        _callbackContext = SynchronizationContext.Current;

        _worker = new Thread(ControlLoop)
        {
            IsBackground = true,
            Name = "NightDriveRadio local audio control"
        };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();

        try
        {
            Invoke(() =>
            {
                lock (_decoderGate)
                {
                    _reader = new AudioFileReader(path);
                    // The app-only gain is applied after the DSP, not via a DAC,
                    // WASAPI endpoint volume or AudioFileReader's shared controls.
                    _reader.Volume = 1f;
                    _dsp = new LocalDsp(_reader);
                    _dsp.SetGains(gainSnapshot);
                    Volatile.Write(ref _durationTicks, Math.Max(0, _reader.TotalTime.Ticks));
                    UpdateDecoderPosition(_reader);
                }

                CreateOutput(); // Init but no audible playback.
            });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Decoder position, which may lead rendered audio by WASAPI's queued buffer.
    /// Reading it never touches the decoder and is safe on the UI timer.
    /// </summary>
    public TimeSpan Position => TimeSpan.FromTicks(Math.Max(0, Volatile.Read(ref _positionTicks)));

    public TimeSpan Duration => TimeSpan.FromTicks(Math.Max(0, Volatile.Read(ref _durationTicks)));
    public bool IsPlaying => !_disposeRequested && _playing;

    public double Volume
    {
        get => Volatile.Read(ref _volume);
        set
        {
            if (_disposeRequested || !double.IsFinite(value)) return;
            Volatile.Write(ref _volume, Math.Clamp(value, 0, 1));
        }
    }

    public double[] Spectrum
    {
        get
        {
            lock (_decoderGate)
                return _dsp is { } dsp ? dsp.Spectrum : [];
        }
    }

    public double Peak
    {
        get
        {
            lock (_decoderGate)
            {
                double value = _dsp?.Peak ?? 0;
                return double.IsFinite(value) ? Math.Max(0, value) : 0;
            }
        }
    }

    public event EventHandler? Ended;
    public event Action<string>? Failed;

    public void SetGains(double[] gains)
    {
        if (_disposeRequested || gains is null) return;
        var snapshot = (double[])gains.Clone();
        LocalDsp? dsp;
        lock (_decoderGate) dsp = !_disposeRequested ? _dsp : null;
        // LocalDsp atomically publishes a coefficient bank; do not make a render
        // callback wait for the settings thread's coefficient calculation.
        dsp?.SetGains(snapshot);
    }

    public void Play()
    {
        Transport(() =>
        {
            if (_playing) return;
            BeginTransition();

            if (_ended)
            {
                ReleaseOutput();
                ResetDecoder(TimeSpan.Zero);
                _ended = false;
            }

            if (_output is null) CreateOutput();
            _playing = true;
            _output!.Play();
        }, "Не удалось воспроизвести локальную запись");
    }

    public void Pause()
    {
        Transport(() =>
        {
            if (!_playing) return;
            BeginTransition();
            _playing = false;
            _output?.Pause(); // True pause retains queued samples for seamless resume.
        }, "Не удалось приостановить локальную запись");
    }

    public void Seek(double fraction)
    {
        if (!double.IsFinite(fraction)) return;
        double clamped = Math.Clamp(fraction, 0, 1);
        Transport(() =>
        {
            long length = Volatile.Read(ref _durationTicks);
            if (length <= 0) return;
            bool resume = _playing;
            BeginTransition();
            _playing = false;
            _ended = false;

            // Flush the old device buffers, including any format converter.
            // Retiring its sample-provider gate first prevents any late decoder Read
            // from racing the position change, even on a device-failure teardown.
            ReleaseOutput();
            long ticks = clamped >= 1 ? length : (long)(length * clamped);
            ResetDecoder(TimeSpan.FromTicks(ticks));
            CreateOutput();
            if (resume)
            {
                _playing = true;
                _output!.Play();
            }
        }, "Не удалось изменить позицию воспроизведения");
    }

    private void ResetDecoder(TimeSpan target)
    {
        lock (_decoderGate)
        {
            var reader = _reader ?? throw new InvalidOperationException("Decoder unavailable.");
            var dsp = _dsp ?? throw new InvalidOperationException("DSP unavailable.");
            reader.CurrentTime = target; // WaveStream rounds to a valid block boundary.
            dsp.Reset();
            UpdateDecoderPosition(reader);
        }
    }

    private void CreateOutput()
    {
        SessionSampleProvider provider;
        lock (_decoderGate)
        {
            provider = new SessionSampleProvider(this,
                _reader ?? throw new InvalidOperationException("Decoder unavailable."),
                _dsp ?? throw new InvalidOperationException("DSP unavailable."));
        }

        // Shared-mode render endpoint only. No exclusive audio, loopback recording,
        // microphone, device settings, system volume, or endpoint volume changes.
        var output = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency(100).Build();
        try
        {
            output.Init(new SampleToWaveProvider(provider));
            long generation = ++_outputGeneration;
            EventHandler<StoppedEventArgs> handler = (_, args) =>
                QueueStopped(output, generation, args.Exception);
            output.PlaybackStopped += handler;
            _output = output;
            _outputProvider = provider;
            _outputHandler = handler;
        }
        catch
        {
            provider.Disable();
            try { output.Dispose(); }
            catch (Exception) { /* preserve the initialization failure */ }
            throw;
        }
    }

    private void ReleaseOutput()
    {
        var old = _output;
        var provider = _outputProvider;
        var handler = _outputHandler;
        _output = null;
        _outputProvider = null;
        _outputHandler = null;
        ++_outputGeneration;
        // Never hold the decoder gate during Stop/Dispose.
        provider?.Disable();
        if (old is null) return;
        if (handler is not null) old.PlaybackStopped -= handler;
        try { old.Stop(); }
        catch (Exception) { /* Dispose also stops/joins; it is still mandatory. */ }
        old.Dispose();
    }

    private void QueueStopped(WasapiPlayer source, long generation, Exception? error)
    {
        // NAudio can raise this on its playback thread. Never stop/join native
        // resources or notify the UI from that thread.
        lock (_commandGate)
        {
            if (_disposeRequested) return;
            _commands.Add(() => HandleStopped(source, generation, error));
        }
    }

    private void HandleStopped(WasapiPlayer source, long generation, Exception? error)
    {
        if (_disposeRequested || !ReferenceEquals(_output, source) ||
            generation != _outputGeneration) return;
        bool wasPlaying = _playing;
        if (!wasPlaying && error is null) return;
        _playing = false;
        long epoch = BeginTransition();

        if (error is not null)
        {
            FailTransport("Локальная запись или устройство вывода недоступны", error, epoch);
            return;
        }

        _ended = true;
        try
        {
            // At EOF the output has drained; only this exact generation may
            // report Ended. No auto-next or playback policy lives in this backend.
            ReleaseOutput();
            Volatile.Write(ref _positionTicks, Volatile.Read(ref _durationTicks));
            lock (_decoderGate) _dsp?.Reset();
            PostNotification(epoch, () => Ended?.Invoke(this, EventArgs.Empty));
        }
        catch (Exception ex)
        {
            FailTransport("Не удалось освободить устройство вывода", ex, epoch);
        }
    }

    private void Transport(Action operation, string failureMessage)
    {
        if (_disposeRequested) return;
        try
        {
            Invoke(() =>
            {
                if (_disposeRequested) return;
                try { operation(); }
                catch (Exception ex)
                {
                    long epoch = BeginTransition();
                    FailTransport(failureMessage, ex, epoch);
                }
            });
        }
        catch (ObjectDisposedException) when (_disposeRequested) { }
    }

    private void FailTransport(string message, Exception error, long epoch)
    {
        _playing = false;
        _ended = false;
        try { ReleaseOutput(); }
        catch (Exception) { /* the provider has already been disabled */ }
        lock (_decoderGate)
        {
            try { _dsp?.Reset(); }
            catch (Exception) { }
        }
        // Public status never includes the original diagnostic message, which
        // may include the user's absolute recording path.
        string safe = $"{message} ({error.GetType().Name})";
        PostNotification(epoch, () => Failed?.Invoke(safe));
    }

    private long BeginTransition() => Interlocked.Increment(ref _notificationEpoch);

    private void PostNotification(long epoch, Action action)
    {
        void Deliver()
        {
            if (_disposeRequested || epoch != Volatile.Read(ref _notificationEpoch)) return;
            try { action(); }
            catch (Exception) { /* A UI subscriber cannot tear down the audio thread. */ }
        }

        if (_callbackContext is { } context)
        {
            try { context.Post(_ => Deliver(), null); }
            catch (Exception) { /* A closed dispatcher no longer needs notifications. */ }
        }
        else
        {
            ThreadPool.QueueUserWorkItem(_ => Deliver());
        }
    }

    private void UpdateDecoderPosition(AudioFileReader reader)
    {
        long ticks = Math.Max(0, reader.CurrentTime.Ticks);
        long duration = Volatile.Read(ref _durationTicks);
        Volatile.Write(ref _positionTicks, duration > 0 ? Math.Min(ticks, duration) : ticks);
    }

    private void ControlLoop()
    {
        try
        {
            foreach (var command in _commands.GetConsumingEnumerable())
                command();
        }
        finally
        {
            _commands.Dispose();
        }
    }

    private void Invoke(Action action)
    {
        if (ReferenceEquals(Thread.CurrentThread, _worker))
        {
            if (_disposeRequested) throw new ObjectDisposedException(nameof(LocalAudioSession));
            action();
            return;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_commandGate)
        {
            if (_disposeRequested) throw new ObjectDisposedException(nameof(LocalAudioSession));
            _commands.Add(() =>
            {
                try { action(); completion.SetResult(true); }
                catch (Exception ex) { completion.SetException(ex); }
            });
        }

        completion.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        Task done;
        lock (_commandGate)
        {
            if (_disposeCompletion is null)
            {
                _disposeCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _disposeRequested = true;
                BeginTransition();
                _playing = false;
                var completion = _disposeCompletion;
                _commands.Add(() =>
                {
                    try
                    {
                        try { ReleaseOutput(); }
                        catch (Exception) { }
                        lock (_decoderGate)
                        {
                            _dsp = null;
                            var reader = _reader;
                            _reader = null;
                            try { reader?.Dispose(); }
                            catch (Exception) { }
                        }
                    }
                    finally
                    {
                        Ended = null;
                        Failed = null;
                        completion.TrySetResult(true);
                    }
                });
                _commands.CompleteAdding();
            }
            done = _disposeCompletion.Task;
        }

        if (!ReferenceEquals(Thread.CurrentThread, _worker))
        {
            done.GetAwaiter().GetResult();
            _worker.Join();
        }
    }

    private static string NormalizeSelectedPath(string localPath)
    {
        if (string.IsNullOrWhiteSpace(localPath) || localPath.Length > 1024 ||
            !Path.IsPathFullyQualified(localPath) || localPath.Length < 4 ||
            !char.IsAsciiLetter(localPath[0]) || localPath[1] != ':' ||
            (localPath[2] != Path.DirectorySeparatorChar && localPath[2] != '/') || localPath.AsSpan(2).Contains(':'))
            throw new ArgumentException("Expected a fully qualified local drive recording.", nameof(localPath));
        // Pure pathname normalization: no speculative filesystem/URL probe here.
        // The controller applies its stricter allowlist before constructing this session.
        return Path.GetFullPath(localPath);
    }

    private sealed class SessionSampleProvider(
        LocalAudioSession owner, AudioFileReader reader, ISampleProvider dsp) : ISampleProvider
    {
        private bool _enabled = true;
        public WaveFormat WaveFormat => dsp.WaveFormat;

        public int Read(Span<float> buffer)
        {
            lock (owner._decoderGate)
            {
                if (!_enabled) return 0;
                int count = dsp.Read(buffer);
                if (count < 0 || count > buffer.Length)
                    throw new InvalidOperationException("Invalid DSP sample count.");

                // Gain after EQ/analysis: volume=0 can still be measured by the
                // session's actual DSP without audible output. No OS gain control.
                float gain = (float)Volatile.Read(ref owner._volume);
                if (gain == 0) buffer[..count].Clear();
                else
                {
                    for (int i = 0; i < count; i++)
                    {
                        float sample = buffer[i] * gain;
                        buffer[i] = float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0;
                    }
                }

                owner.UpdateDecoderPosition(reader);
                return count;
            }
        }

        public void Disable()
        {
            // Wait only for an in-flight sample pull. Subsequent reads end
            // immediately, even if a failed native endpoint calls back again.
            lock (owner._decoderGate) _enabled = false;
        }
    }
}
