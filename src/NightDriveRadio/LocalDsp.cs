using System.Threading;
using NAudio.Wave;

namespace NightDriveRadio;

/// <summary>
/// Local PCM-only equalizer and analyzer. This provider never opens a file;
/// the caller supplies the authorized local decoder. All state needed by
/// the audio thread is allocated in the constructor or by SetGains.
/// </summary>
public sealed class LocalDsp : ISampleProvider
{
    private const int BandCount = 10;
    private const int FftSize = 2048;
    private const double Q = 1.4142135623730951; // roughly one-octave bell
    private const double SampleCeiling = .985;
    private const double MeterFloorDb = -72;
    private static readonly double[] Centers =
        { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    private readonly ISampleProvider _source;
    private readonly int _channels, _sampleRate, _smoothingFrames;
    private readonly double _limiterRelease;
    private readonly double[] _z1, _z2;
    private readonly Biquad[] _current = new Biquad[BandCount];
    private readonly Biquad[] _increments = new Biquad[BandCount];

    // Only the UI/settings thread constructs a bank. The audio thread owns
    // all mutable filters and acquires the complete published bank at once.
    private SettingsBank _published;
    private SettingsBank _active;
    private int _transitionFrames;
    private double _headroom = 1, _headroomIncrement, _limiterGain = 1;
    private int _resetRequested, _resetApplied;
    private int _channelCursor, _analysisFrame;
    private bool _atEof;

    private readonly double[] _samples, _fftReal = new double[FftSize], _fftImag = new double[FftSize];
    private readonly double[] _window = new double[FftSize], _cos = new double[FftSize / 2],
        _sin = new double[FftSize / 2], _power = new double[BandCount];
    private readonly int[] _bitReverse = new int[FftSize], _binBand = new int[FftSize / 2 + 1];
    private readonly double _windowPowerScale;
    private double _analysisPeak;

    // Fixed snapshot storage, one writer, immutable-by-copy public reads.
    // The audio thread never allocates a new array to publish a spectrum.
    private readonly double[] _spectrum = new double[BandCount];
    private int _spectrumEpoch;
    private double _peak;

    public LocalDsp(ISampleProvider source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        WaveFormat = source.WaveFormat ?? throw new ArgumentException("Source has no wave format.", nameof(source));
        _channels = WaveFormat.Channels;
        _sampleRate = WaveFormat.SampleRate;
        if (_channels < 1 || _channels > 64 || _sampleRate <= 0)
            throw new ArgumentException("Unsupported PCM sample rate or channel count.", nameof(source));

        _smoothingFrames = Math.Clamp((int)Math.Round(_sampleRate * .020), 16, 20000);
        _limiterRelease = 1 - Math.Exp(-1.0 / Math.Max(1, _sampleRate * .115));
        _z1 = new double[BandCount * _channels];
        _z2 = new double[BandCount * _channels];
        _samples = new double[_channels * FftSize];

        double windowEnergy = 0;
        for (int i = 0, reversed = 0; i < FftSize; i++)
        {
            // Periodic Hann; one-sided power normalization below uses the
            // actual squared-window energy, not an arbitrary display scale.
            double window = .5 - .5 * Math.Cos(2 * Math.PI * i / FftSize);
            _window[i] = window;
            windowEnergy += window * window;
            _bitReverse[i] = reversed;
            int bit = FftSize >> 1;
            while (bit != 0 && (reversed & bit) != 0) { reversed ^= bit; bit >>= 1; }
            reversed |= bit;
        }
        for (int i = 0; i < FftSize / 2; i++)
        {
            double phase = -2 * Math.PI * i / FftSize;
            _cos[i] = Math.Cos(phase);
            _sin[i] = Math.Sin(phase);
        }
        _windowPowerScale = 1.0 / (FftSize * windowEnergy);

        _binBand[0] = -1; // never display a DC offset as bass/music
        for (int k = 1; k <= FftSize / 2; k++)
        {
            double f = (double)k * _sampleRate / FftSize;
            int band = 0;
            while (band < BandCount - 1 && f >= Math.Sqrt(Centers[band] * Centers[band + 1])) band++;
            // Do not attribute ultrasonic content to the 16 kHz band.
            _binBand[k] = f <= Centers[BandCount - 1] * Math.Sqrt(2) ? band : -1;
        }

        _published = _active = MakeBank(new double[BandCount]);
        Array.Copy(_active.Filters, _current, BandCount);
        _headroom = _active.Headroom;
    }

    /// <summary>The source's existing interleaved PCM format is preserved.</summary>
    public WaveFormat WaveFormat { get; }

    /// <summary>
    /// Ten octave-band post-EQ power readings, normalized from -72 dBFS
    /// (0) to 0 dBFS (1). DC is excluded; unresolvable/empty bands are zero.
    /// Returned storage is detached from the reusable audio-side snapshot.
    /// </summary>
    public double[] Spectrum
    {
        get
        {
            var result = new double[BandCount];
            if (Volatile.Read(ref _resetRequested) != Volatile.Read(ref _resetApplied)) return result;

            // Usually one copy. Keep the UI bounded if the realtime writer
            // happens to be pre-empted during its ten-scalar publication.
            var spin = new SpinWait();
            for (int i = 0; i < 10; i++)
            {
                int version = Volatile.Read(ref _spectrumEpoch);
                if ((version & 1) == 0)
                {
                    for (int b = 0; b < BandCount; b++) result[b] = Volatile.Read(ref _spectrum[b]);
                    if (version == Volatile.Read(ref _spectrumEpoch))
                    {
                        if (Volatile.Read(ref _resetRequested) != Volatile.Read(ref _resetApplied))
                            Array.Clear(result);
                        return result;
                    }
                }
                spin.SpinOnce();
            }

            // In the rare pre-emption case each scalar is still an actual
            // finite band measurement (possibly adjacent FFT windows).
            for (int b = 0; b < BandCount; b++) result[b] = Volatile.Read(ref _spectrum[b]);
            if (Volatile.Read(ref _resetRequested) != Volatile.Read(ref _resetApplied)) Array.Clear(result);
            return result;
        }
    }

    /// <summary>Highest absolute output sample across all channels in the latest FFT window, 0..1.</summary>
    public double Peak => Volatile.Read(ref _resetRequested) == Volatile.Read(ref _resetApplied)
        ? Volatile.Read(ref _peak) : 0;

    /// <summary>
    /// Gains in dB, one per band in ascending center-frequency order.
    /// Caller-owned arrays are never retained. Peak response calibration
    /// happens here on the settings side, not in the audio callback.
    /// </summary>
    public void SetGains(double[] gains)
    {
        ArgumentNullException.ThrowIfNull(gains);
        if (gains.Length != BandCount)
            throw new ArgumentException("Exactly ten equalizer gains are required.", nameof(gains));

        // MakeBank clamps every input, and only its derived coefficients are
        // published. Gain arrays subsequently edited by the UI are harmless.
        SettingsBank next = MakeBank(gains);
        Volatile.Write(ref _published, next);
    }

    /// <summary>
    /// Request a reset after the caller has repositioned its local source.
    /// The audio thread consumes it at the next Read boundary, so seek and
    /// audio state never concurrently mutate a biquad or FFT buffer.
    /// </summary>
    public void Reset() => Interlocked.Increment(ref _resetRequested);

    // Array overload retained for the isolated diagnostic entry point;
    // NAudio.Core 3.4's actual ISampleProvider contract is span-based.
    public int Read(float[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (offset < 0 || count < 0 || offset > buffer.Length - count)
            throw new ArgumentOutOfRangeException(nameof(count), "Requested PCM span is outside the buffer.");
        return Read(buffer.AsSpan(offset, count));
    }

    public int Read(Span<float> buffer)
    {
        int count = buffer.Length;
        SettingsBank target = Volatile.Read(ref _published);
        int requestedReset = Volatile.Read(ref _resetRequested);
        if (requestedReset != _resetApplied) ClearState(target, requestedReset);
        if (count == 0) return 0;

        int read = _source.Read(buffer);
        if (read < 0 || read > count) throw new InvalidOperationException("PCM provider returned an invalid read length.");
        if (read == 0)
        {
            if (!_atEof)
            {
                PublishSilence();
                _atEof = true;
            }
            return 0;
        }
        _atEof = false;

        // Work in interleaved frame groups. Most sources return whole frames;
        // retaining the channel cursor also handles a short partial frame
        // without swapping L/R state or reading beyond the returned samples.
        int sample = 0;
        int end = read;
        while (sample < end)
        {
            if (_channelCursor == 0)
            {
                if (!ReferenceEquals(target, _active)) BeginTransition(target);
                StepTransition();
            }

            int take = Math.Min(_channels - _channelCursor, end - sample);
            double framePeak = 0;
            for (int i = 0; i < take; i++)
            {
                int channel = _channelCursor + i;
                float input = buffer[sample + i];
                double value = float.IsFinite(input) ? input * _headroom : 0;
                value = ApplyFilters(channel, value);
                // The filter chain is double precision. A hostile provider
                // can still deliver pathological magnitudes; fail finite
                // and prevent a float cast from becoming infinity.
                value = double.IsFinite(value) ? Math.Clamp(value, -1.0e12, 1.0e12) : 0;
                buffer[sample + i] = (float)value;
                framePeak = Math.Max(framePeak, Math.Abs(value));
            }

            // Linked peak protection: calibrated EQ headroom handles steady
            // boosts, while a sample-peak limiter handles transients and
            // already-hot decoders. This attenuates the frame instead of
            // hard clipping individual samples; no clipping or NaN escapes.
            double required = framePeak > SampleCeiling ? SampleCeiling / framePeak : 1;
            if (required < _limiterGain) _limiterGain = required;
            else _limiterGain = Math.Min(required, _limiterGain + (1 - _limiterGain) * _limiterRelease);

            for (int i = 0; i < take; i++)
            {
                int channel = _channelCursor + i;
                double value = buffer[sample + i] * _limiterGain;
                // Numeric guard at the safety ceiling only. Ordinarily the
                // linked limiter already guarantees this range.
                value = Math.Clamp(value, -SampleCeiling, SampleCeiling);
                buffer[sample + i] = (float)value;
                _samples[channel * FftSize + _analysisFrame] = value;
                _analysisPeak = Math.Max(_analysisPeak, Math.Abs(value));
            }

            sample += take;
            _channelCursor += take;
            if (_channelCursor == _channels)
            {
                _channelCursor = 0;
                _analysisFrame++;
                if (_analysisFrame == FftSize) PublishAnalysis();
            }
        }
        return read;
    }

    private double ApplyFilters(int channel, double input)
    {
        int baseIndex = channel * BandCount;
        double x = input;
        for (int b = 0; b < BandCount; b++)
        {
            int k = baseIndex + b;
            Biquad c = _current[b];
            if (c.IsIdentity && _z1[k] == 0 && _z2[k] == 0) continue;
            // Direct form II transposed. Each band has two separate state
            // values for EACH interleaved channel, never shared across L/R.
            double y = c.B0 * x + _z1[k];
            double z1 = c.B1 * x - c.A1 * y + _z2[k];
            double z2 = c.B2 * x - c.A2 * y;
            if (!double.IsFinite(y) || !double.IsFinite(z1) || !double.IsFinite(z2))
            {
                _z1[k] = _z2[k] = 0;
                x = 0;
                continue;
            }
            // Avoid denormal decay on quiet baselines.
            _z1[k] = Math.Abs(z1) < 1e-24 ? 0 : z1;
            _z2[k] = Math.Abs(z2) < 1e-24 ? 0 : z2;
            x = y;
        }
        return x;
    }

    private void BeginTransition(SettingsBank next)
    {
        _active = next;
        _transitionFrames = _smoothingFrames;
        for (int b = 0; b < BandCount; b++)
            _increments[b] = Biquad.Difference(next.Filters[b], _current[b], _transitionFrames);

        // A boost may require lower pre-gain immediately; upward recovery is
        // smoothed with coefficients. The safety limiter covers transitions.
        _headroom = Math.Min(_headroom, next.Headroom);
        _headroomIncrement = (next.Headroom - _headroom) / _transitionFrames;
    }

    private void StepTransition()
    {
        if (_transitionFrames <= 0) return;
        _transitionFrames--;
        if (_transitionFrames == 0)
        {
            Array.Copy(_active.Filters, _current, BandCount);
            _headroom = _active.Headroom;
            return;
        }
        // Real second-order normalized stable denominator coefficients
        // form a convex region. Short linear interpolation keeps a
        // continuous filter state without rebuilding/restarting the source.
        for (int b = 0; b < BandCount; b++)
            _current[b] = Biquad.Add(_current[b], _increments[b]);
        _headroom += _headroomIncrement;
    }

    private SettingsBank MakeBank(double[] gains)
    {
        var filters = new Biquad[BandCount];
        bool boosted = false;
        double nyquist = _sampleRate / 2.0;
        for (int b = 0; b < BandCount; b++)
        {
            double gain = double.IsFinite(gains[b]) ? Math.Clamp(gains[b], -6, 6) : 0;
            double f = Centers[b];
            // Avoid a bell centered at/too close to Nyquist, where the
            // bilinear frequency warping would turn it into a poorly
            // conditioned filter. Unsupported UI bands are neutral.
            if (Math.Abs(gain) < 1e-9 || f >= nyquist * .94)
            {
                filters[b] = Biquad.Identity;
                continue;
            }

            double a = Math.Pow(10, gain / 40);
            double w = 2 * Math.PI * f / _sampleRate;
            double cos = Math.Cos(w);
            double alpha = Math.Sin(w) / (2 * Q);
            double a0 = 1 + alpha / a;
            filters[b] = new Biquad((1 + alpha * a) / a0, -2 * cos / a0,
                (1 - alpha * a) / a0, -2 * cos / a0, (1 - alpha / a) / a0);
            if (gain > 0) boosted = true;
        }

        double headroom = 1;
        if (boosted)
        {
            // Calibrate the actual *combined* response rather than blindly
            // summing every +dB slider. A log grid resolves the low bells;
            // also examine each usable center and a linear high-frequency grid.
            double maxPower = 1;
            double low = Math.Min(1, nyquist * .001);
            double high = nyquist * .999;
            double ratio = high / low;
            for (int i = 0; i <= 1024; i++)
            {
                double f = low * Math.Pow(ratio, i / 1024.0);
                maxPower = Math.Max(maxPower, ResponsePower(filters, f));
            }
            for (int i = 1; i < 256; i++)
                maxPower = Math.Max(maxPower, ResponsePower(filters, nyquist * i / 256.0));
            for (int i = 0; i < BandCount; i++)
                if (Centers[i] < nyquist) maxPower = Math.Max(maxPower, ResponsePower(filters, Centers[i]));

            // 0.75 dB additional guard for the sampled maximum and smoothing.
            // A linked limiter remains the final non-clipping guarantee.
            headroom = Math.Pow(10, -.75 / 20) / Math.Sqrt(maxPower);
        }

        return new SettingsBank(filters, headroom);
    }

    private double ResponsePower(Biquad[] filters, double frequency)
    {
        double w = 2 * Math.PI * frequency / _sampleRate;
        double cos = Math.Cos(w), sin = Math.Sin(w);
        double cos2 = cos * cos - sin * sin, sin2 = 2 * sin * cos;
        double combined = 1;
        for (int b = 0; b < filters.Length; b++)
        {
            Biquad c = filters[b];
            if (c.IsIdentity) continue;
            double nr = c.B0 + c.B1 * cos + c.B2 * cos2;
            double ni = -c.B1 * sin - c.B2 * sin2;
            double dr = 1 + c.A1 * cos + c.A2 * cos2;
            double di = -c.A1 * sin - c.A2 * sin2;
            double den = dr * dr + di * di;
            combined *= (nr * nr + ni * ni) / Math.Max(1e-24, den);
        }
        return double.IsFinite(combined) ? combined : 1;
    }

    private void PublishAnalysis()
    {
        Array.Clear(_power);
        for (int channel = 0; channel < _channels; channel++)
        {
            int baseIndex = channel * FftSize;
            for (int i = 0; i < FftSize; i++)
            {
                int j = _bitReverse[i];
                _fftReal[j] = _samples[baseIndex + i] * _window[i];
                _fftImag[j] = 0;
            }

            // Iterative radix-2 complex FFT, all tables and work buffers reused.
            for (int length = 2; length <= FftSize; length <<= 1)
            {
                int half = length >> 1, stride = FftSize / length;
                for (int block = 0; block < FftSize; block += length)
                for (int i = 0; i < half; i++)
                {
                    int a = block + i, b = a + half, tw = i * stride;
                    double re = _fftReal[b] * _cos[tw] - _fftImag[b] * _sin[tw];
                    double im = _fftReal[b] * _sin[tw] + _fftImag[b] * _cos[tw];
                    double ar = _fftReal[a], ai = _fftImag[a];
                    _fftReal[a] = ar + re; _fftImag[a] = ai + im;
                    _fftReal[b] = ar - re; _fftImag[b] = ai - im;
                }
            }

            for (int k = 1; k <= FftSize / 2; k++)
            {
                int band = _binBand[k];
                if (band < 0) continue;
                double re = _fftReal[k], im = _fftImag[k];
                // Average channel powers rather than summing/mixing PCM:
                // stereo antiphase must not falsely read as silence.
                double oneSided = k == FftSize / 2 ? 1 : 2;
                _power[band] += (re * re + im * im) * _windowPowerScale * oneSided;
            }
        }

        Interlocked.Increment(ref _spectrumEpoch);
        for (int b = 0; b < BandCount; b++)
        {
            double mean = _power[b] / _channels;
            double db = mean > 0 ? 10 * Math.Log10(mean) : MeterFloorDb;
            double normalized = double.IsFinite(db) ? Math.Clamp((db - MeterFloorDb) / -MeterFloorDb, 0, 1) : 0;
            Volatile.Write(ref _spectrum[b], normalized);
        }
        Volatile.Write(ref _peak, Math.Clamp(_analysisPeak, 0, 1));
        Interlocked.Increment(ref _spectrumEpoch);

        _analysisFrame = 0;
        _analysisPeak = 0;
    }

    private void PublishSilence()
    {
        Interlocked.Increment(ref _spectrumEpoch);
        for (int i = 0; i < BandCount; i++) Volatile.Write(ref _spectrum[i], 0);
        Volatile.Write(ref _peak, 0);
        Interlocked.Increment(ref _spectrumEpoch);
    }

    private void ClearState(SettingsBank target, int version)
    {
        Array.Clear(_z1);
        Array.Clear(_z2);
        Array.Clear(_samples);
        _analysisFrame = _channelCursor = _transitionFrames = 0;
        _analysisPeak = 0;
        _atEof = false;
        _limiterGain = 1;
        _active = target;
        Array.Copy(target.Filters, _current, BandCount);
        _headroom = target.Headroom;
        _headroomIncrement = 0;
        PublishSilence();
        Volatile.Write(ref _resetApplied, version);
    }

    // Only created by MakeBank. The private array is never subsequently
    // mutated; the audio thread copies/interpolates it into its own storage.
    private sealed class SettingsBank
    {
        public readonly Biquad[] Filters;
        public readonly double Headroom;
        public SettingsBank(Biquad[] filters, double headroom) { Filters = filters; Headroom = headroom; }
    }

    private readonly record struct Biquad(double B0, double B1, double B2, double A1, double A2)
    {
        public static Biquad Identity => new(1, 0, 0, 0, 0);
        public bool IsIdentity => B0 == 1 && B1 == 0 && B2 == 0 && A1 == 0 && A2 == 0;
        public static Biquad Difference(Biquad to, Biquad from, int frames)
            => new((to.B0 - from.B0) / frames, (to.B1 - from.B1) / frames,
                (to.B2 - from.B2) / frames, (to.A1 - from.A1) / frames, (to.A2 - from.A2) / frames);
        public static Biquad Add(Biquad a, Biquad b)
            => new(a.B0+b.B0, a.B1+b.B1, a.B2+b.B2, a.A1+b.A1, a.A2+b.A2);
    }
}
