"""Deterministic, original environmental audio for Night Drive Radio.

Only noise, non-periodic droplet impulses and low distant traffic wash.
No recordings, samples, music, tonal sequences, voices or external files.
Run with Python 3 and NumPy: python docs/GenerateAmbience.py
"""
from pathlib import Path
import math
import wave
import numpy as np

RATE = 32000
SECONDS = 28
OVERLAP = 2
LENGTH = RATE * SECONDS
FADE = RATE * OVERLAP
SOURCE_N = LENGTH + FADE
ASSET_DIR = Path(__file__).resolve().parents[1] / "assets"


def noise(rng, n, low, high, tilt=0.0):
    """Continuous broad-band colored noise, with DC rejected."""
    x = rng.standard_normal(n)
    f = np.fft.rfftfreq(n, 1.0 / RATE)
    hpf = (f / np.sqrt(f * f + low * low)) ** 2
    lpf = 1.0 / np.sqrt(1.0 + (f / high) ** 6)
    slope = ((f + low) / (1000.0 + low)) ** tilt
    shaped = np.fft.irfft(np.fft.rfft(x) * hpf * lpf * slope, n=n)
    shaped -= np.mean(shaped)
    return shaped / max(1e-12, float(np.std(shaped)))


def smooth_random(rng, n, period, low, high):
    knots = np.arange(0, n + period, period, dtype=np.int64)
    values = rng.uniform(low, high, len(knots))
    return np.interp(np.arange(n), knots, values)


def stereo_noise(rng, n, low, high, tilt, independence):
    common = noise(rng, n, low, high, tilt)
    left = noise(rng, n, low, high, tilt)
    right = noise(rng, n, low, high, tilt)
    c = math.sqrt(1 - independence)
    s = math.sqrt(independence)
    return np.column_stack((c * common + s * left, c * common + s * right))


def make_tap(rng, longer):
    duration = rng.uniform(.020, .054) if longer else rng.uniform(.008, .030)
    n = max(40, int(duration * RATE))
    a = rng.uniform(.0007, .0032)
    decay = duration * rng.uniform(.22, .40)
    t = np.arange(n) / RATE
    # Short, broad impact with a very small glass-surface body. This is
    # filtered random noise, not an oscillator or pitched sound.
    imp = noise(rng, n, rng.uniform(280, 880), rng.uniform(2600, 6400), -.18)
    body = noise(rng, n, 170, 1900, -.35)
    env = np.minimum(1, t / a) * np.exp(-t / decay)
    env *= np.minimum(1, (duration - t) / .004).clip(0, 1)
    v = (.73 * imp + .27 * body) * env
    return v / max(1e-12, float(np.max(np.abs(v))))


def rain():
    rng = np.random.default_rng(20261230)
    # A quiet, diffuse hiss above a lower broad-band windshield patter.
    # Slight density variation avoids an artificial perfectly static bed.
    bed = stereo_noise(rng, SOURCE_N, 360, 5900, -.24, .24)
    patter = stereo_noise(rng, SOURCE_N, 140, 2200, -.22, .29)
    sheen = stereo_noise(rng, SOURCE_N, 1300, 9100, -.12, .48)
    density = smooth_random(rng, SOURCE_N, int(RATE * .22), .76, 1.22)
    slow = smooth_random(rng, SOURCE_N, int(RATE * 1.65), .91, 1.08)
    result = (.53 * bed + .25 * patter + .14 * sheen) * (density * slow)[:, None]

    # Reuse a large bank of differently shaped short noise impacts.
    small = [make_tap(rng, False) for _ in range(29)]
    large = [make_tap(rng, True) for _ in range(17)]
    # Non-periodic Poisson-like timing, varying apparent distance and stereo
    # position. Small impacts blend with rain bed; rare close ones are audible
    # but never sharp enough to compete with a radio program.
    sec = .026
    while sec < SOURCE_N / RATE:
        close = rng.random() < .105
        bank = large if close else small
        tap = bank[int(rng.integers(len(bank)))]
        start = int(sec * RATE)
        end = min(start + len(tap), SOURCE_N)
        gain = rng.uniform(.36, .74) if close else rng.uniform(.09, .29)
        pan = rng.uniform(.08, .92)
        result[start:end, 0] += tap[:end-start] * gain * math.sqrt(1 - pan)
        result[start:end, 1] += tap[:end-start] * gain * math.sqrt(pan)
        sec += rng.exponential(.044)
    return result


def traffic():
    rng = np.random.default_rng(20261231)
    # Distant tire wash and a low, broad road rumble. No tonal motor loop,
    # horns or distinctive sampled vehicles.
    low = stereo_noise(rng, SOURCE_N, 34, 260, -.42, .11)
    wash = stereo_noise(rng, SOURCE_N, 170, 1200, -.35, .29)
    slow = smooth_random(rng, SOURCE_N, int(RATE * 1.15), .71, 1.18)
    result = (.29 * low + .17 * wash) * slow[:, None]
    # Sparse pass-bys: the low part swells slightly later than the tire
    # hiss, and stereo balance drifts at the same time. Noise remains
    # broad-band throughout; no pitch, revving note or melody.
    for center, duration, direction, strength in (
        (2.1, 5.8, 1, .41),
        (11.4, 7.9, -1, .63),
        (21.5, 6.1, 1, .49),
        (30.8, 6.8, -1, .43),
    ):
        start_t = max(0.0, center - duration / 2)
        end_t = min(SOURCE_N / RATE, center + duration / 2)
        start = int(start_t * RATE)
        end = min(SOURCE_N, int(end_t * RATE))
        n = end - start
        if n <= 0:
            continue
        t = start / RATE + np.arange(n) / RATE
        p = np.clip((t - (center - duration / 2)) / duration, 0, 1)
        fade = np.sin(np.pi * p) ** 2.2
        rumble = noise(rng, n, 41, 315, -.52)
        tire = noise(rng, n, 225, 1600, -.32)
        # Approaching hiss gives way to a lower receding wash.
        spectral = .54 - .26 * p
        event = ((1 - spectral) * rumble + spectral * tire) * fade * strength
        pan = np.clip(.50 + direction * .29 * (2 * p - 1), .10, .90)
        result[start:end, 0] += event * np.sqrt(1 - pan)
        result[start:end, 1] += event * np.sqrt(pan)
    return result


def crossfade_loop(source):
    """End-to-start equal-power overlap; final sample joins source[LENGTH]."""
    x = source[:LENGTH].copy()
    phase = np.linspace(0, np.pi / 2, FADE, endpoint=True)
    fade_in = np.sin(phase)
    fade_out = np.cos(phase)
    x[:FADE, :] = source[:FADE, :] * fade_in[:, None] + source[LENGTH:LENGTH+FADE, :] * fade_out[:, None]
    return x


def write_wav(name, source, rms_db, peak_cap):
    data = crossfade_loop(source)
    data -= np.mean(data, axis=0)
    target = 10 ** (rms_db / 20)
    gain = target / max(1e-12, float(np.sqrt(np.mean(data * data))))
    gain = min(gain, peak_cap / max(1e-12, float(np.max(np.abs(data)))))
    data *= gain
    peak = float(np.max(np.abs(data)))
    rms = float(np.sqrt(np.mean(data * data)))
    # Signed 16-bit stereo PCM, no codecs or proprietary sample packs.
    pcm = np.rint(data * 32767).astype("<i2")
    path = ASSET_DIR / name
    # Only replace our own named output, keeping the previous file intact
    # until the complete WAV has been written.
    tmp = path.with_suffix(".tmp")
    with wave.open(str(tmp), "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(pcm.tobytes())
    tmp.replace(path)
    seam_delta = np.abs(data[0, :] - data[-1, :])
    print(f"{name}: {LENGTH/RATE:.1f}s stereo {RATE}Hz PCM16; "
          f"peak {20*math.log10(max(peak,1e-12)):.2f} dBFS; "
          f"RMS {20*math.log10(max(rms,1e-12)):.2f} dBFS; "
          f"seam sample delta {np.max(seam_delta):.5f}; {path.stat().st_size} bytes")


def main():
    ASSET_DIR.mkdir(parents=True, exist_ok=True)
    write_wav("rain.wav", rain(), -28.0, .185)
    write_wav("traffic.wav", traffic(), -34.0, .120)


if __name__ == "__main__":
    main()

