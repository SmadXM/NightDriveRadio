using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NightDriveRadio;

/// <summary>Silent bundled-video witness in a non-activating offscreen window.
/// No app settings, user files, audio input, network source or visible player.</summary>
internal static class VideoProbe
{
    internal static int Run(string resultPath)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var backdrop=new VideoBackdrop();
        var window=new Window{Content=backdrop,Width=320,Height=180,Left=-16000,Top=-16000,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowActivated=false,
            ShowInTaskbar=false,AllowsTransparency=false,Opacity=0,Background=Brushes.Black};
        var results=new System.Collections.Generic.List<object>();
        bool passed=true;
        try
        {
            window.Show();
            foreach(string scene in new[]{"rain-city","dry-ring","snow-quarter"})
            {
                backdrop.UpdateScene(scene,true);
                bool requireLoop=scene=="rain-city";
                var frame=new DispatcherFrame();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
                timer.Tick+=(_,_)=>{
                    if((backdrop.IsPlaying&&backdrop.Position.TotalMilliseconds>450&&(!requireLoop||backdrop.LoopCount>0))||backdrop.State==VideoBackdrop.PlaybackState.Failed||backdrop.State==VideoBackdrop.PlaybackState.Missing||watch.Elapsed.TotalSeconds>(requireLoop?21:10))frame.Continue=false;
                };
                timer.Start();Dispatcher.PushFrame(frame);timer.Stop();
                bool played=backdrop.IsPlaying&&backdrop.Position.TotalMilliseconds>450&&backdrop.DecoderOpen&&backdrop.Silent&&(!requireLoop||backdrop.LoopCount>0);
                int loops=backdrop.LoopCount;
                double position=backdrop.Position.TotalSeconds;
                string state=backdrop.State.ToString();
                backdrop.UpdateScene(scene,false);
                bool closed=!backdrop.DecoderOpen&&!backdrop.IsPlaying&&backdrop.Silent;
                results.Add(new{scene,played,position,state,closed,loops});
                passed&=played&&closed;
            }
        }
        finally{backdrop.Dispose();window.Close();app.Shutdown();}
        File.WriteAllText(resultPath,JsonSerializer.Serialize(new{passed,results},new JsonSerializerOptions{WriteIndented=true}));
        return passed?0:1;
    }
}
