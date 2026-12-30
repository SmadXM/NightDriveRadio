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
        using var audio = new AudioController { Volume = 0 };
        var fixture = Path.Combine(AppContext.BaseDirectory, "assets", "rain.wav");
        audio.AddFiles(new[] { fixture });
        bool inert = audio.Tracks.Count == 1 && !audio.IsPlaying && audio.Position == TimeSpan.Zero;
        audio.Select(0, play: true);
        var frame = new DispatcherFrame();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool progressed = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (audio.IsPlaying && audio.Duration.TotalSeconds > 20 && audio.Position.TotalMilliseconds > 200)
            {
                progressed = true;
                frame.Continue = false;
            }
            else if (watch.Elapsed.TotalSeconds > 8) frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        var state = new { inert, progressed, durationSeconds = audio.Duration.TotalSeconds, positionSeconds = audio.Position.TotalSeconds, audio.Status, volume = audio.Volume, fixture = "own rain.wav" };
        audio.Toggle();
        bool paused = !audio.IsPlaying;
        File.WriteAllText(resultPath, JsonSerializer.Serialize(new { state, paused }, new JsonSerializerOptions { WriteIndented = true }));
        return inert && progressed && paused ? 0 : 1;
    }
}
