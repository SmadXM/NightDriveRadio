using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Threading;

namespace NightDriveRadio;

internal static class QueueProbe
{
    public static int Run(string resultPath)
    {
        using var audio = new AudioController { Volume = 0 };
        string rain=Path.Combine(AppContext.BaseDirectory,"assets","rain.wav");
        string traffic=Path.Combine(AppContext.BaseDirectory,"assets","traffic.wav");
        string unavailable=Path.Combine(AppContext.BaseDirectory,"assets","not-present-demo.wav");
        // Syntactic inert fixture URI. This domain is never contacted.
        const string fixtureStation="https://example.invalid/night-radio";
        var settings = new RadioSettings { LocalFiles=new(){rain,traffic,unavailable}, Stations=new(){new("Synthetic radio",fixtureStation)}, QueueOrder=new(){traffic,fixtureStation,rain,unavailable} };
        audio.RestorePlaylist(settings);
        bool inert=!audio.IsPlaying && audio.Tracks.Select(x=>x.Source).SequenceEqual(settings.QueueOrder);
        audio.Select(2,true); // our rain WAV, explicitly silent app volume.
        var frame=new DispatcherFrame(); var watch=System.Diagnostics.Stopwatch.StartNew();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=(_,_)=>{ if((audio.IsPlaying && audio.Position.TotalMilliseconds>200)||watch.Elapsed.TotalSeconds>8)frame.Continue=false;};
        timer.Start(); Dispatcher.PushFrame(frame);timer.Stop();
        bool opened=audio.IsPlaying && audio.Duration.TotalSeconds>20 && audio.Position.TotalMilliseconds>200;
        bool moved=audio.Move(2,0)&&audio.Current?.Source==rain&&audio.CurrentIndex==0&&audio.IsPlaying;
        bool removedOther=audio.RemoveAt(2)&&audio.Current?.Source==rain&&audio.IsPlaying; // station metadata only
        bool removedActive=audio.RemoveAt(0)&&!audio.IsPlaying&&audio.Tracks.All(t=>t.Source!=rain)&&audio.Tracks.Any(t=>t.Source==unavailable);
        bool noFixtureDeleted=File.Exists(rain)&&File.Exists(traffic);
        using var shuffle=new AudioController{Volume=0};
        shuffle.RestorePlaylist(settings); shuffle.Select(0,false);
        shuffle.Shuffle=true;shuffle.RepeatMode="all";
        string first=shuffle.Current!.Source;
        shuffle.Next();string second=shuffle.Current!.Source;
        shuffle.Next();string third=shuffle.Current!.Source;
        shuffle.Next();bool fullCycle=shuffle.Current!.Source==first;
        shuffle.Previous();bool previous=shuffle.Current!.Source==third;
        shuffle.Pause();bool idle=!shuffle.IsPlaying && shuffle.Position==TimeSpan.Zero && shuffle.Volume==0;
        bool localOnly=new[]{first,second,third}.Distinct().Count()==3&&!new[]{first,second,third}.Contains(fixtureStation);
        shuffle.RepeatMode="unknown";bool repeatBounded=shuffle.RepeatMode=="off";
        var result=new {inert,opened,moved,removedOther,removedActive,noFixtureDeleted,remaining=audio.Tracks.Count,volume=audio.Volume,fullCycle,previous,idle,localOnly,repeatBounded};
        File.WriteAllText(resultPath,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
        return inert&&opened&&moved&&removedOther&&removedActive&&noFixtureDeleted&&fullCycle&&previous&&idle&&localOnly&&repeatBounded?0:1;
    }
}
