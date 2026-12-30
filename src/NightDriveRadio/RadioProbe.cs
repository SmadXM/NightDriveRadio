using System;
using System.IO;
using System.Windows.Threading;
using System.Text.Json;

namespace NightDriveRadio;

internal static class RadioProbe
{
    // Native decode/readback smoke, explicitly silent and solely on our own generated noise fixture.
    public static int Run(string resultPath)
    {
        using var audio = new AudioController { Volume = 0.00005 };
        audio.Volume = 0;
        if (audio.Volume != 0) return 1;
        var fixture = Path.Combine(AppContext.BaseDirectory, "assets", "rain.wav");
        audio.SetEqualizerGains(new double[] { 0, 0, 0, -3, 0, 6, 0, 0, 0, 0 });
        audio.AddFiles(new[] { fixture });
        bool inert = audio.Tracks.Count == 1 && !audio.IsPlaying && audio.Position == TimeSpan.Zero;
        audio.Select(0, play: true);
        var frame = new DispatcherFrame();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool progressed = false;
        bool actualSpectrum = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (audio.IsPlaying && audio.Duration.TotalSeconds > 20 && audio.Position.TotalMilliseconds > 200)
            {
                progressed = true;
                actualSpectrum = audio.EqAvailable && audio.Spectrum.Length == 10 && audio.Spectrum.Any(v => double.IsFinite(v) && v > 0) && audio.Peak > 0;
                frame.Continue = false;
            }
            else if (watch.Elapsed.TotalSeconds > 8) frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        var legacy = JsonSerializer.Deserialize<RadioSettings>("{}")!;
        var malformed = JsonSerializer.Deserialize<RadioSettings>("""{"EqualizerGains":[-9,"bad",12,1]}""")!;
        bool eqSettings = legacy.EqualizerGains.SequenceEqual(new double[10]) && malformed.EqualizerGains.SequenceEqual(new double[] {-6,0,6,1,0,0,0,0,0,0});
        var state = new { inert, progressed, actualSpectrum, eqSettings, durationSeconds = audio.Duration.TotalSeconds, positionSeconds = audio.Position.TotalSeconds, audio.Status, volume = audio.Volume, fixture = "own rain.wav" };
        audio.Toggle();
        bool paused = !audio.IsPlaying;
        File.WriteAllText(resultPath, JsonSerializer.Serialize(new { state, paused }, new JsonSerializerOptions { WriteIndented = true }));
        return inert && progressed && actualSpectrum && eqSettings && paused ? 0 : 1;
    }
}
