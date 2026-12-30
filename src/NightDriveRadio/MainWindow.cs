using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Ellipse=System.Windows.Shapes.Ellipse;
using Line=System.Windows.Shapes.Line;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NightDriveRadio;

public sealed class MainWindow : Window
{
    private static readonly Brush Back=Ink("#0C0D0E"), PanelBrush=Ink("#F318191B"),
        Soft=Ink("#292A2C"), Edge=Ink("#3B3D40"), TextInk=Ink("#DDDAD3"),
        Dim=Ink("#9A9B97"), Gold=Ink("#F6AD55"), GoldDark=Ink("#492F19");
    private static readonly Brush DisplayInk=Ink("#FFB45D"), DisplayDim=Ink("#BD8750");
    private static readonly FontFamily MonoFace=new("Cascadia Mono, Consolas");
    private sealed record SceneChoice(string Id,string Title,string Asset,string Description,double Precipitation,bool Snow,double Traffic,double GlassBottom,double GlassLeft)
    {
        public bool IsDry=>Id=="dry-ring";
        public bool HasRain=>Id=="rain-city";
    }
    private static readonly SceneChoice[] Scenes=
    {
        new("rain-city","Дождливый центр","cockpit.png","Мокрый асфальт, городской дождь",.4,false,.55,.645,.115),
        new("dry-ring","Ночной проспект","cockpit-dry.png","Сухая дорога, огни трассы",0,false,.8,.54,.23),
        new("snow-quarter","Зимняя улица","cockpit-snow.png","Тихий снег, холодный город",.35,true,.38,.59,.14)
    };
    private readonly bool _preview;
    private readonly bool _previewPlaylist; private readonly bool _previewCompact; private readonly bool _previewEqualizer; private readonly bool _previewSleep;
    private Button _shuffleButton=null!,_repeatButton=null!,_sleepButton=null!,_sleepCancel=null!;
    private FrameworkElement _sleepPanel=null!;
    private TextBlock _sleepInfo=null!;
    private bool _sleepOpen;
    private long? _sleepDeadline;
    private static readonly string[] EqBands={"31","62","125","250","500","1k","2k","4k","8k","16k"};
    private const double EqLimit=6;
    private double[] _eqGains=new double[10];
    private readonly Slider[] _eqSliders=new Slider[10];
    private readonly TextBlock[] _eqValues=new TextBlock[10];
    private readonly Border[] _eqMeters=new Border[10];
    private Border _eqPeak=null!;
    private ScaleTransform _eqPeakScale=null!;
    private TextBlock _eqInfo=null!;
    private Button _eqButton=null!;
    private FrameworkElement _eqPanel=null!;
    private bool _eqOpen,_eqUpdating;
    private readonly string? _previewScene;
    private readonly RadioSettings _loaded;
    private readonly AudioController _audio=new();
    private readonly AmbienceController _ambience=new();
    private readonly HashSet<string> _favorites;
    private readonly DispatcherTimer _clock,_saveTimer;
    private readonly Style _buttonStyle,_sliderStyle,_itemStyle;
    private Grid _root=null!,_scene=null!;
    private RainOverlay _rain=null!;
    private Image _sceneImage=null!;
    private VideoBackdrop _video=null!;
    private Button _motionButton=null!,_customVideoButton=null!,_returnRouteButton=null!;
    private string? _explicitLocalVideo; // Session only; never saved.
    // Session-local switch: reduced-motion preference needs no settings
    // migration, and animation can be stopped instantly without pausing music.
    private bool _motionRequested=true,_closing;
    private SceneChoice _currentScene=Scenes[0];
    private readonly Dictionary<string,Button> _sceneOptions=new(StringComparer.Ordinal);
    private Popup _scenePopup=null!,_mixPopup=null!;
    private Button _sceneButton=null!,_mixButton=null!;
    private TextBlock _precipLabel=null!,_rainSoundLabel=null!,_trafficSoundLabel=null!,_soundHint=null!;
    private Slider _rainSound=null!,_trafficSound=null!;
    private double _rainSoundVolume=.5,_trafficVolume=.18;
    private FrameworkElement _brandSub=null!,_playlistPanel=null!;
    private sealed record QueueKey(string Source,bool IsStream);
    private readonly List<(QueueKey Key,TextBlock State)> _queueStates=new();
    private QueueKey? _selectedQueue;
    private bool _favoritesOnly;
    private ListBox _playlist=null!;
    private TextBox _searchBox=null!;
    private TextBlock _searchHint=null!,_queueHint=null!;
    private Button _allFilter=null!,_favoriteFilter=null!,_queuePlay=null!,_queueFavorite=null!,_queueUp=null!,_queueDown=null!,_queueRemove=null!;
    private TextBlock _time=null!,_current=null!,_source=null!,_status=null!,_elapsed=null!,
        _duration=null!,_volumeText=null!,_playlistCount=null!,_playlistEmpty=null!,_notice=null!;
    private Button _play=null!,_star=null!,_showPlaylist=null!,_rainButton=null!,
        _wiperButton=null!,_ambienceButton=null!,_compactButton=null!,_previous=null!,_next=null!;
    private Slider _seek=null!,_volume=null!,_rainAmount=null!;
    private RotateTransform _knobAngle=null!;
    private Border _knobFocus=null!;
    private bool _syncing,_dirty,_compact,_playlistOpen,_restoreMax;
    private int _listCount=-1;
    private double _lastRain=.4,_fullWidth=1280,_fullHeight=790;

    public MainWindow(bool preview=false,string? previewScene=null,bool previewPlaylist=false,bool previewCompact=false,bool previewEqualizer=false,bool previewSleep=false)
    {
        _preview=preview;_previewScene=previewScene;_previewPlaylist=preview&&previewPlaylist;_previewCompact=preview&&previewCompact;_previewEqualizer=preview&&previewEqualizer;_previewSleep=preview&&previewSleep;
        Title="Night Drive Radio · ночной эфир";
        try
        {
            Icon=BitmapFrame.Create(new Uri("pack://application:,,,/assets/app.ico",UriKind.Absolute),
                BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        }
        catch (Exception ex) when (ex is IOException or UriFormatException or
            NotSupportedException or InvalidOperationException) { /* Default shell icon if resource is absent. */ }
        FontFamily=new FontFamily("Segoe UI"); FontSize=13; Foreground=TextInk; Background=Back;
        SnapsToDevicePixels=true; UseLayoutRounding=true;
        WindowStartupLocation=WindowStartupLocation.CenterScreen; MinWidth=800; MinHeight=480;
        Width=Math.Min(1280,Math.Max(MinWidth,SystemParameters.WorkArea.Width-48));
        Height=Math.Min(790,Math.Max(MinHeight,SystemParameters.WorkArea.Height-44));
        _fullWidth=Width;_fullHeight=Height;
        try {_loaded=preview?new RadioSettings():RadioSettings.Load();}
        catch {_loaded=new RadioSettings();}
        _favorites=new HashSet<string>(_loaded.Favorites??new(),StringComparer.Ordinal);
        _audio.Volume=_loaded.Volume;
        _audio.Shuffle=_loaded.Shuffle;
        _audio.RepeatMode=NormalizeRepeat(_loaded.RepeatMode);
        _eqGains=NormalizeEq(_loaded.EqualizerGains);
        _audio.SetEqualizerGains((double[])_eqGains.Clone());
        if(!preview)
            _audio.RestorePlaylist(_loaded);
        else if(_previewPlaylist)
        {
            // Real app-owned ambient assets, metadata-only, never opened or played in a preview.
            _audio.AddFiles(new[]{Path.Combine(AppContext.BaseDirectory,"assets","rain.wav"),Path.Combine(AppContext.BaseDirectory,"assets","traffic.wav")});
            if(_audio.Current is { } first)_selectedQueue=KeyOf(first);
        }
        // Environment audio remains off until the user's explicit toggle; settings are never autoplayed.
        _rainSoundVolume=Clamp01(_loaded.RainSoundVolume,.5);
        _trafficVolume=Clamp01(_loaded.TrafficVolume,.18);
        _ambience.RainVolume=0;_ambience.TrafficVolume=_trafficVolume;
        _buttonStyle=MakeButtonStyle();_sliderStyle=MakeSliderStyle();_itemStyle=MakeItemStyle();
        _clock=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(250)};
        _clock.Tick+=(_,_)=>{CheckSleepDeadline();if(IsVisible&&WindowState!=WindowState.Minimized)RefreshTransport();};
        _saveTimer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(650)};
        _saveTimer.Tick+=(_,_)=>{_saveTimer.Stop();SaveSettings(false);};
        BuildContent();
        _audio.Changed+=(_,_)=>RefreshTransport();
        _playlistOpen=_previewPlaylist&&!_previewEqualizer&&!_previewSleep;
        _eqOpen=_previewEqualizer&&!_previewSleep;_sleepOpen=_previewSleep;
        ApplyCompact(preview?_previewCompact:_loaded.Compact,initial:true);
        RefreshTransport();
        Loaded+=(_,_)=>{if(!_preview)_clock.Start();SyncVideoPlayback();};
        StateChanged+=(_,_)=>SyncVideoPlayback();
        IsVisibleChanged+=(_,_)=>SyncVideoPlayback();
        Closed+=(_,_)=>{_closing=true;_video.Dispose();_rain.MotionEnabled=false;_scenePopup.IsOpen=false;_mixPopup.IsOpen=false;_clock.Stop();_saveTimer.Stop();if(_dirty&&!_preview)SaveSettings(false);_audio.Dispose();_ambience.Dispose();};
        PreviewKeyDown+=OnKeyDown;
    }

    private void BuildContent()
    {
        _root=new Grid{Background=Back,ClipToBounds=true};
        _scene=new Grid{ClipToBounds=true,IsHitTestVisible=false,Background=Gradient("#131F2A","#081019",90)};
        // Share the image's coordinates with the windshield overlay at every viewport aspect.
        var art=new Grid{Width=1672,Height=941,ClipToBounds=true,Background=Gradient("#233240","#071018",90)};
        var requested=FindScene(_preview?_previewScene:_loaded.SceneId)??Scenes[0];
        var bitmap=LoadCockpit(requested);
        _currentScene=requested;
        if(bitmap is null)
        {
            _currentScene=Scenes[0];
            bitmap=LoadCockpit(_currentScene);
        }
        _sceneImage=new Image{Source=bitmap,Stretch=Stretch.Fill};
        art.Children.Add(_sceneImage);
        _video=new VideoBackdrop();
        _video.StateChanged+=ApplyVideoPresentation;
        art.Children.Add(_video);
        bool restored=!_preview&&string.Equals(_currentScene.Id,_loaded.SceneId,StringComparison.Ordinal);
        double initialPrecipitation=_currentScene.IsDry?0:restored?Clamp01(_loaded.RainIntensity,_currentScene.Precipitation):_currentScene.Precipitation;
        _rain=new RainOverlay{RainIntensity=initialPrecipitation,SnowMode=_currentScene.Snow,
            TrafficIntensity=_currentScene.Traffic,WindshieldBottom=_currentScene.GlassBottom,WindshieldLeftBottom=_currentScene.GlassLeft,Wipers=restored&&!_currentScene.IsDry&&_loaded.Wipers,MotionEnabled=false};
        _lastRain=initialPrecipitation>.01?initialPrecipitation:Math.Max(.15,_currentScene.Precipitation);
        ApplySoundMix();
        art.Children.Add(_rain);
        _scene.Children.Add(new Viewbox{Stretch=Stretch.UniformToFill,Child=art});
        _scene.Children.Add(new Border{Height=95,VerticalAlignment=VerticalAlignment.Top,Background=Gradient("#A0061018","#00061018",90)});
        _scene.Children.Add(new Border{Height=300,VerticalAlignment=VerticalAlignment.Bottom,
            Background=new LinearGradientBrush(new GradientStopCollection{
                new(Color.FromArgb(0,5,11,16),0),new(Color.FromArgb(80,5,11,16),.46),
                new(Color.FromArgb(215,5,11,16),1)},90)});
        _root.Children.Add(_scene);
        _root.Children.Add(BuildHeader());
        _root.Children.Add(BuildDock());
        _playlistPanel=BuildPlaylist();
        System.Windows.Controls.Panel.SetZIndex(_playlistPanel,3);
        _root.Children.Add(_playlistPanel);
        _eqPanel=BuildEqualizer();System.Windows.Controls.Panel.SetZIndex(_eqPanel,4);_root.Children.Add(_eqPanel);
        _sleepPanel=BuildSleepPanel();System.Windows.Controls.Panel.SetZIndex(_sleepPanel,5);_root.Children.Add(_sleepPanel);
        Content=_root;
    }

    private FrameworkElement BuildHeader()
    {
        var g=new Grid{Margin=new Thickness(20,15,20,0),VerticalAlignment=VerticalAlignment.Top};
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        // Small, composed brand signature. The cockpit is the hero, not a row of bubbles.
        var brand=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var name=new StackPanel{Orientation=Orientation.Horizontal};
        name.Children.Add(new Border{Width=3,Height=20,Background=Gold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)});
        name.Children.Add(Txt("NIGHT DRIVE",19,TextInk,FontWeights.SemiBold));
        var radio=Mono(" / RADIO",10,DisplayDim);radio.VerticalAlignment=VerticalAlignment.Bottom;radio.Margin=new Thickness(2,0,0,4);name.Children.Add(radio);
        brand.Children.Add(name);g.Children.Add(brand);

        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        _sceneButton=Btn(_currentScene.Title+" ▾",()=>{if(_preview)return;_mixPopup.IsOpen=false;_scenePopup.IsOpen=true;},"Выбрать ночной маршрут");
        _sceneButton.Padding=new Thickness(9,4,9,4);_sceneButton.Margin=new Thickness(0,0,5,0);
        _brandSub=_sceneButton;actions.Children.Add(_brandSub);
        _scenePopup=BuildScenePopup();
        _motionButton=Btn("Кадр",ToggleVideo,"Движущийся видеомаршрут / статичный кадр. Видео всегда без звука.");
        _motionButton.Margin=new Thickness(0,0,5,0);
        _motionButton.Padding=new Thickness(8,4,8,4);
        actions.Children.Add(_motionButton);
        _mixButton=Btn("Атмосфера ▾",()=>{if(_preview)return;_scenePopup.IsOpen=false;_mixPopup.IsOpen=true;},"Осадки, дворники и микшер окружения");
        _mixButton.Margin=new Thickness(0,0,5,0);actions.Children.Add(_mixButton);
        _mixPopup=BuildMixPopup();
        _ambienceButton=Btn("Фон · выкл.",()=>{if(_preview)return;ApplySoundMix();_ambience.Enabled=!_ambience.Enabled;RefreshTransport();},
            "Оригинальные атмосферные петли · независимо от громкости музыки");
        _ambienceButton.Margin=new Thickness(0,0,5,0);actions.Children.Add(_ambienceButton);
        actions.Children.Add(new Border{Width=1,Height=20,Background=Edge,Margin=new Thickness(4,0,8,0)});
        _time=Mono("",14,Gold);_time.VerticalAlignment=VerticalAlignment.Center;_time.Margin=new Thickness(0,0,9,0);
        _time.ToolTip="Местное время";actions.Children.Add(_time);
        _compactButton=Btn("Компактно",()=>ApplyCompact(!_compact),"Переключить компактный режим");actions.Children.Add(_compactButton);
        var frame=Card(actions,new Thickness(5),3);Grid.SetColumn(frame,1);g.Children.Add(frame);return g;
    }

    private Popup BuildScenePopup()
    {
        var content=new StackPanel{Width=245};
        content.Children.Add(Txt("НОЧНЫЕ МАРШРУТЫ",11,Gold,FontWeights.Bold));
        foreach(var choice in Scenes)
        {
            var option=Btn(choice.Title,()=>SetScene(choice.Id),choice.Description);
            option.Margin=new Thickness(0,8,0,0);option.HorizontalAlignment=HorizontalAlignment.Stretch;
            content.Children.Add(option);_sceneOptions.Add(choice.Id,option);
            var description=Txt(choice.Description,11,Dim);description.Margin=new Thickness(5,3,0,0);content.Children.Add(description);
        }
        var divider=new Border{Height=1,Background=Edge,Margin=new Thickness(0,12,0,9)};
        content.Children.Add(divider);
        _customVideoButton=Btn("Своё видео…",SelectLocalVideo,"Выбрать локальный MP4 без звука; только на этот сеанс");
        _customVideoButton.HorizontalAlignment=HorizontalAlignment.Stretch;content.Children.Add(_customVideoButton);
        _returnRouteButton=Btn("Вернуть маршрут",ReturnRoute,"Убрать своё видео, вернуться к штатному маршруту");
        _returnRouteButton.HorizontalAlignment=HorizontalAlignment.Stretch;_returnRouteButton.Margin=new Thickness(0,7,0,0);
        _returnRouteButton.Visibility=Visibility.Collapsed;content.Children.Add(_returnRouteButton);
        return MakePopup(_sceneButton,content);
    }
    private Popup BuildMixPopup()
    {
        var content=new StackPanel{Width=270};
        content.Children.Add(Txt("ПОГОДА / ЗВУК",11,Gold,FontWeights.Bold));
        var weather=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,9,0,7)};
        _rainButton=Btn("Дождь",ToggleRain,"Включить или выключить осадки");weather.Children.Add(_rainButton);
        _wiperButton=Btn("Дворники",()=>{if(_currentScene.IsDry||_video.IsPlaying)return;_rain.Wipers=!_rain.Wipers;MarkDirty();RefreshTransport();},"Переключить дворники");
        _wiperButton.Margin=new Thickness(6,0,0,0);weather.Children.Add(_wiperButton);content.Children.Add(weather);
        _precipLabel=Txt("",12,Dim);content.Children.Add(_precipLabel);
        _rainAmount=SliderControl(0,1,_rain.RainIntensity,"Интенсивность осадков");
        _rainAmount.Margin=new Thickness(1,2,1,7);
        _rainAmount.ValueChanged+=(_,e)=>{if(_syncing||_currentScene.IsDry||_video.IsPlaying)return;_rain.RainIntensity=e.NewValue;if(e.NewValue>.01)_lastRain=e.NewValue;ApplySoundMix();MarkDirty();RefreshTransport();};
        content.Children.Add(_rainAmount);
        content.Children.Add(new Border{Height=1,Background=Edge,Margin=new Thickness(0,5,0,11)});
        content.Children.Add(Txt("ЗВУК ОКРУЖЕНИЯ",11,Gold,FontWeights.Bold));
        _rainSoundLabel=Txt("",12,Dim);_rainSoundLabel.Margin=new Thickness(0,9,0,1);content.Children.Add(_rainSoundLabel);
        _rainSound=SliderControl(0,1,_rainSoundVolume,"Громкость дождя, независимо от музыки");
        _rainSound.ValueChanged+=(_,e)=>{if(_syncing)return;_rainSoundVolume=e.NewValue;ApplySoundMix();MarkDirty();RefreshTransport();};
        content.Children.Add(_rainSound);
        _trafficSoundLabel=Txt("",12,Dim);_trafficSoundLabel.Margin=new Thickness(0,8,0,1);content.Children.Add(_trafficSoundLabel);
        _trafficSound=SliderControl(0,1,_trafficVolume,"Громкость дорожной атмосферы");
        _trafficSound.ValueChanged+=(_,e)=>{if(_syncing)return;_trafficVolume=e.NewValue;ApplySoundMix();MarkDirty();RefreshTransport();};
        content.Children.Add(_trafficSound);
        _soundHint=Txt("",11,Dim);_soundHint.TextWrapping=TextWrapping.Wrap;_soundHint.Margin=new Thickness(0,9,0,0);content.Children.Add(_soundHint);
        return MakePopup(_mixButton,content);
    }
    private static Popup MakePopup(FrameworkElement target,UIElement child)=>new()
    {
        PlacementTarget=target,Placement=PlacementMode.Bottom,VerticalOffset=6,
        StaysOpen=false,AllowsTransparency=true,PopupAnimation=PopupAnimation.Fade,
        Child=Card(child,new Thickness(13),3)
    };

    private FrameworkElement BuildDock()
    {
        var outer=new StackPanel{VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Stretch,
            MaxWidth=1020,Margin=new Thickness(18,0,18,14)};
        var content=new StackPanel();
        // Recessed amber display. It shows only the player's real state, no simulated EQ.
        var lcd=new Grid();
        lcd.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        lcd.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        lcd.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        lcd.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        lcd.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        lcd.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        _source=Mono("",10,DisplayDim);
        _source.VerticalAlignment=VerticalAlignment.Center;_source.TextTrimming=TextTrimming.CharacterEllipsis;lcd.Children.Add(_source);
        var modes=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        _shuffleButton=LCDMode("SHUF",ToggleShuffle,"Перемешивание очереди: переключить");modes.Children.Add(_shuffleButton);
        _repeatButton=LCDMode("RPT OFF",CycleRepeat,"Повтор: выкл. / все / одна запись");modes.Children.Add(_repeatButton);
        _sleepButton=LCDMode("SLEEP",ToggleSleepPanel,"Таймер сна · выключает музыку и звуки приложения");modes.Children.Add(_sleepButton);
        Grid.SetColumn(modes,1);lcd.Children.Add(modes);
        _status=Mono("",10,DisplayDim);_status.TextTrimming=TextTrimming.CharacterEllipsis;
        _status.MaxWidth=175;_status.HorizontalAlignment=HorizontalAlignment.Right;_status.VerticalAlignment=VerticalAlignment.Center;_status.Margin=new Thickness(10,0,0,0);
        Grid.SetColumn(_status,2);lcd.Children.Add(_status);
        _current=Txt("",21,DisplayInk,FontWeights.Normal);_current.FontFamily=new FontFamily("Segoe UI");
        _current.TextTrimming=TextTrimming.CharacterEllipsis;_current.Margin=new Thickness(0,3,0,3);
        Grid.SetRow(_current,1);Grid.SetColumnSpan(_current,3);lcd.Children.Add(_current);
        var timeline=new Grid();
        timeline.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(54)});
        timeline.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        timeline.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(65)});
        _elapsed=Mono("0:00",11,DisplayInk);_elapsed.VerticalAlignment=VerticalAlignment.Center;timeline.Children.Add(_elapsed);
        _seek=SliderControl(0,1,0,"Позиция в записи");_seek.Margin=new Thickness(2,0,7,0);
        _seek.ValueChanged+=(_,e)=>{if(!_syncing&&!_seek.IsMouseCaptureWithin)_audio.Seek(e.NewValue);};
        _seek.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((_,_)=>{if(!_syncing)_audio.Seek(_seek.Value);}));
        _seek.PreviewMouseLeftButtonUp+=(_,_)=>{if(!_syncing)_audio.Seek(_seek.Value);};
        Grid.SetColumn(_seek,1);timeline.Children.Add(_seek);
        _duration=Mono("—",11,DisplayInk);_duration.ToolTip="Оставшееся время";_duration.TextAlignment=TextAlignment.Right;
        _duration.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(_duration,2);timeline.Children.Add(_duration);
        Grid.SetRow(timeline,2);Grid.SetColumnSpan(timeline,3);lcd.Children.Add(timeline);
        content.Children.Add(new Border{Background=Gradient("#18130D","#0C0A08",90),
            BorderBrush=Ink("#4D3D2D"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(2),Padding=new Thickness(13,7,13,6),Child=lcd});
        var controls=new Grid{Margin=new Thickness(0,8,0,0)};
        controls.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        controls.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        controls.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var transport=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        _previous=Btn("│◀",()=>_audio.Previous(),"Предыдущая запись");_previous.MinWidth=45;_previous.Height=36;_previous.FontSize=13;_previous.Padding=new Thickness(7,3,7,3);transport.Children.Add(_previous);
        _play=Btn("▶",()=>_audio.Toggle(),"Воспроизведение / пауза · Пробел");_play.MinWidth=57;_play.Height=36;_play.FontSize=18;_play.Padding=new Thickness(7,3,7,3);
        _play.Background=GoldDark;_play.Foreground=Gold;_play.BorderBrush=Ink("#825931");_play.Margin=new Thickness(3,0,3,0);transport.Children.Add(_play);
        _next=Btn("▶│",()=>_audio.Next(),"Следующая запись");_next.MinWidth=45;_next.Height=36;_next.FontSize=13;_next.Padding=new Thickness(7,3,7,3);transport.Children.Add(_next);controls.Children.Add(transport);
        var commands=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,0,12,0)};
        _star=Btn("☆",ToggleFavorite,"Добавить или убрать текущую запись из избранного");_star.MinWidth=33;_star.FontSize=17;_star.Padding=new Thickness(5,3,5,3);commands.Children.Add(_star);
        var files=Btn("+ Файлы",AddFilesDialog,"Выбрать локальные аудиофайлы");files.Margin=new Thickness(3,0,0,0);commands.Children.Add(files);
        var station=Btn("+ Радио",AddStationDialog,"Добавить прямую ссылку на интернет-радио");station.Margin=new Thickness(3,0,0,0);commands.Children.Add(station);
        _showPlaylist=Btn("Список",TogglePlaylist,"Открыть плейлист");_showPlaylist.Margin=new Thickness(3,0,0,0);commands.Children.Add(_showPlaylist);
        _eqButton=Btn("EQ",ToggleEqualizer,"Десятиполосный эквалайзер для локальных файлов");
        _eqButton.Margin=new Thickness(3,0,0,0);AutomationProperties.SetName(_eqButton,"Эквалайзер");commands.Children.Add(_eqButton);
        Grid.SetColumn(commands,1);controls.Children.Add(commands);
        var sound=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        sound.Children.Add(new Border{Width=1,Height=33,Background=Edge,Margin=new Thickness(0,0,10,0)});
        var readout=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
        var volumeLine=new Grid();volumeLine.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});volumeLine.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        volumeLine.Children.Add(Mono("VOL",10,Dim));_volumeText=Mono("",11,Gold);Grid.SetColumn(_volumeText,1);volumeLine.Children.Add(_volumeText);readout.Children.Add(volumeLine);
        _volume=SliderControl(0,1,_audio.Volume,"Громкость музыки · стрелки клавиатуры");_volume.Width=74;_volume.Margin=new Thickness(0,3,0,0);
        AutomationProperties.SetName(_volume,"Громкость музыки");
        _volume.ValueChanged+=(_,e)=>{if(_syncing)return;_audio.Volume=e.NewValue;RefreshVolumeDial();MarkDirty();};
        readout.Children.Add(_volume);sound.Children.Add(readout);sound.Children.Add(BuildVolumeDial());
        Grid.SetColumn(sound,2);controls.Children.Add(sound);content.Children.Add(controls);
        // Solid, slightly beveled graphite fascia; no translucent glass or icon tile.
        var inner=new Border{Background=Gradient("#27282B","#171819",90),BorderBrush=Ink("#464749"),
            BorderThickness=new Thickness(1,1,1,0),Padding=new Thickness(10,9,10,9),CornerRadius=new CornerRadius(4),Child=content};
        outer.Children.Add(new Border{Background=Ink("#0A0B0B"),BorderBrush=Ink("#060708"),BorderThickness=new Thickness(2),CornerRadius=new CornerRadius(6),Padding=new Thickness(2),Child=inner});
        _notice=Txt("",11,Dim);_notice.HorizontalAlignment=HorizontalAlignment.Right;_notice.Margin=new Thickness(4,4,4,0);_notice.Visibility=Visibility.Collapsed;outer.Children.Add(_notice);return outer;
    }

    private FrameworkElement BuildVolumeDial()
    {
        // A genuine rotary control: bevel, grip grooves and one calibrated position index.
        const double diameter=46,center=23;
        var dial=new Grid{Width=diameter,Height=diameter,Cursor=Cursors.SizeNS,Focusable=true,
            ToolTip="Громкость музыки · потяни вверх / вниз, прокрути колесо или используй стрелки"};
        AutomationProperties.SetName(dial,"Регулятор громкости музыки");
        AutomationProperties.SetHelpText(dial,"Вверх или вправо увеличить; вниз или влево уменьшить");
        var shadow=new Ellipse{Width=44,Height=44,Fill=Ink("#08090A"),Margin=new Thickness(0,2,0,0)};
        dial.Children.Add(shadow);
        var rim=new Ellipse{Width=43,Height=43,Fill=Gradient("#535456","#1B1C1D",90),Stroke=Ink("#0B0B0C"),StrokeThickness=1};
        dial.Children.Add(rim);
        var grooves=new Canvas{Width=diameter,Height=diameter,IsHitTestVisible=false};
        for(int i=0;i<32;i++)
        {
            double a=i*Math.PI/16,dx=Math.Cos(a),dy=Math.Sin(a);
            grooves.Children.Add(new Line{X1=center+dx*17.9,Y1=center+dy*17.9,
                X2=center+dx*20.8,Y2=center+dy*20.8,Stroke=i%2==0?Ink("#111213"):Ink("#737578"),
                Opacity=.65,StrokeThickness=.8});
        }
        dial.Children.Add(grooves);
        dial.Children.Add(new Ellipse{Width=36,Height=36,Fill=Gradient("#3E3F40","#111213",125),Stroke=Ink("#070809"),StrokeThickness=1});
        var faceBrush=new RadialGradientBrush(Color.FromRgb(55,56,57),Color.FromRgb(29,30,31))
            {Center=new Point(.38,.31),GradientOrigin=new Point(.3,.24),RadiusX=.72,RadiusY=.72};
        dial.Children.Add(new Ellipse{Width=30,Height=30,Fill=faceBrush,Stroke=Ink("#555657"),StrokeThickness=.65});
        var tickLayer=new Grid{Width=diameter,Height=diameter,IsHitTestVisible=false,RenderTransformOrigin=new Point(.5,.5)};
        _knobAngle=new RotateTransform(-135+270*_audio.Volume);tickLayer.RenderTransform=_knobAngle;
        tickLayer.Children.Add(new Border{Width=2.7,Height=6.5,Background=Gold,CornerRadius=new CornerRadius(.8),
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,5,0,0)});
        dial.Children.Add(tickLayer);
        _knobFocus=new Border{BorderBrush=Brushes.Transparent,BorderThickness=new Thickness(1.2),CornerRadius=new CornerRadius(23),IsHitTestVisible=false};
        dial.Children.Add(_knobFocus);
        dial.GotKeyboardFocus+=(_,_)=>_knobFocus.BorderBrush=Gold;
        dial.LostKeyboardFocus+=(_,_)=>_knobFocus.BorderBrush=Brushes.Transparent;
        Point anchor=new();double original=0;
        dial.MouseLeftButtonDown+=(_,e)=>
        {
            dial.Focus();anchor=e.GetPosition(this);original=_audio.Volume;dial.CaptureMouse();e.Handled=true;
        };
        dial.MouseMove+=(_,e)=>
        {
            if(!dial.IsMouseCaptured||e.LeftButton!=MouseButtonState.Pressed)return;
            Point p=e.GetPosition(this);SetDialVolume(original+(anchor.Y-p.Y+p.X-anchor.X)/180.0);e.Handled=true;
        };
        dial.MouseLeftButtonUp+=(_,e)=>{if(dial.IsMouseCaptured)dial.ReleaseMouseCapture();e.Handled=true;};
        dial.MouseWheel+=(_,e)=>{SetDialVolume(_audio.Volume+Math.Sign(e.Delta)*.03);e.Handled=true;};
        dial.PreviewKeyDown+=(_,e)=>
        {
            switch(e.Key)
            {
                case Key.Up:case Key.Right:SetDialVolume(_audio.Volume+.02);break;
                case Key.Down:case Key.Left:SetDialVolume(_audio.Volume-.02);break;
                case Key.Home:SetDialVolume(0);break;
                case Key.End:SetDialVolume(1);break;
                default:return;
            }
            e.Handled=true;
        };
        return dial;
    }

    private void SetDialVolume(double value)
    {
        if(_preview||!double.IsFinite(value))return;
        // The native Slider remains the shared value and keyboard-accessible UIA range.
        _volume.Value=Math.Clamp(value,0,1);
    }
    private void RefreshVolumeDial()
    {
        if(_knobAngle is not null)_knobAngle.Angle=-135+270*_audio.Volume;
        if(_volumeText is not null)_volumeText.Text=$"{_audio.Volume*100:0}%";
    }

    private static string NormalizeRepeat(string? mode)=>mode is "all" or "one"?mode:"off";
    private Button LCDMode(string caption,Action action,string tooltip)
    {
        var b=Btn(caption,action,tooltip);b.FontFamily=MonoFace;b.FontSize=10;
        b.MinHeight=20;b.Height=20;b.MinWidth=45;b.Padding=new Thickness(6,1,6,1);
        b.Margin=new Thickness(3,0,0,0);b.Foreground=DisplayDim;b.Background=Ink("#261C13");
        b.BorderBrush=Ink("#5A422D");return b;
    }
    private void ToggleShuffle()
    {
        if(_preview)return;_audio.Shuffle=!_audio.Shuffle;MarkDirty();RefreshTransport();
    }
    private void CycleRepeat()
    {
        if(_preview)return;_audio.RepeatMode=NormalizeRepeat(_audio.RepeatMode) switch{"off"=>"all","all"=>"one",_=>"off"};
        MarkDirty();RefreshTransport();
    }
    private void UpdateMode(Button button,bool enabled)
    {
        button.Background=enabled?GoldDark:Ink("#261C13");
        button.Foreground=enabled?DisplayInk:DisplayDim;
        button.BorderBrush=enabled?Ink("#926235"):Ink("#5A422D");
    }
    private void RefreshModes()
    {
        if(_shuffleButton is null)return;
        bool shuffle=_audio.Shuffle;_shuffleButton.Content=shuffle?"SHUF ON":"SHUF";
        UpdateMode(_shuffleButton,shuffle);
        AutomationProperties.SetName(_shuffleButton,shuffle?"Перемешивание включено":"Перемешивание выключено");
        string repeat=NormalizeRepeat(_audio.RepeatMode);
        _repeatButton.Content=repeat switch{"all"=>"RPT ALL","one"=>"RPT 1",_=>"RPT OFF"};
        UpdateMode(_repeatButton,repeat!="off");
        AutomationProperties.SetName(_repeatButton,repeat switch{"all"=>"Повтор всей очереди","one"=>"Повтор одной записи",_=>"Повтор выключен"});
        RefreshSleep();
    }
    private FrameworkElement BuildSleepPanel()
    {
        var content=new StackPanel();
        var top=new Grid{Margin=new Thickness(0,0,0,7)};
        top.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        top.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var title=Txt("Таймер сна",18,TextInk,FontWeights.SemiBold);top.Children.Add(title);
        var close=Btn("×",()=>{_sleepOpen=false;RefreshSleepVisibility();},"Закрыть настройки таймера");close.MinWidth=28;close.Padding=new Thickness(4,2,4,2);
        Grid.SetColumn(close,1);top.Children.Add(close);content.Children.Add(top);
        _sleepInfo=Mono("ВЫКЛЮЧЕН",12,DisplayInk);_sleepInfo.Margin=new Thickness(0,0,0,8);content.Children.Add(_sleepInfo);
        var choices=new UniformGrid{Rows=1,Columns=4};
        foreach(int duration in new[]{15,30,60,90})
        {
            int minutes=duration;
            var option=Btn($"{minutes} мин",()=>StartSleep(minutes),$"Остановить звук приложения через {minutes} минут");
            option.Margin=new Thickness(0,0,4,0);option.Padding=new Thickness(5,6,5,6);choices.Children.Add(option);
        }
        content.Children.Add(choices);
        var description=Txt("По истечении времени музыка ставится на паузу, а звуки окружения выключаются. Только в этой сессии.",11,Dim);
        description.TextWrapping=TextWrapping.Wrap;description.Margin=new Thickness(0,8,0,8);content.Children.Add(description);
        _sleepCancel=Btn("Отменить таймер",CancelSleep,"Отменить таймер, не меняя состояние воспроизведения");
        _sleepCancel.HorizontalAlignment=HorizontalAlignment.Right;_sleepCancel.Padding=new Thickness(8,5,8,5);content.Children.Add(_sleepCancel);
        var frame=Card(content,new Thickness(12),3);frame.Width=302;frame.HorizontalAlignment=HorizontalAlignment.Right;
        frame.VerticalAlignment=VerticalAlignment.Bottom;frame.Margin=new Thickness(0,0,20,180);frame.Visibility=Visibility.Collapsed;
        return frame;
    }
    private void ToggleSleepPanel()
    {
        if(_preview)return;
        if(_compact)ApplyCompact(false);
        _sleepOpen=!_sleepOpen;
        if(_sleepOpen){_scenePopup.IsOpen=false;_mixPopup.IsOpen=false;_eqOpen=false;_playlistOpen=false;RefreshEqualizerVisibility();RefreshPlaylistVisibility();}
        RefreshSleepVisibility();RefreshSleep();
    }
    private void RefreshSleepVisibility()
    {
        if(_sleepPanel is not null)_sleepPanel.Visibility=_sleepOpen&&!_compact?Visibility.Visible:Visibility.Collapsed;
    }
    private void StartSleep(int minutes)
    {
        if(_preview||minutes is not (15 or 30 or 60 or 90))return;
        _sleepDeadline=Stopwatch.GetTimestamp()+checked((long)minutes*60*Stopwatch.Frequency);
        _sleepOpen=false;RefreshSleepVisibility();RefreshSleep();
        SetNotice($"Таймер сна: {minutes} мин · только Night Drive Radio");
    }
    private void CancelSleep()
    {
        if(_preview)return;
        _sleepDeadline=null;RefreshSleep();SetNotice("Таймер сна отменён");
    }
    private void CheckSleepDeadline()
    {
        if(_preview||_sleepDeadline is not long deadline||Stopwatch.GetTimestamp()<deadline)return;
        _sleepDeadline=null; // Clear first: Pause can synchronously publish a Changed event.
        _ambience.Enabled=false;_audio.Pause();RefreshSleep();
        SetNotice("Таймер сна завершён · музыка на паузе, фон выключен");
        RefreshTransport();
    }
    private void RefreshSleep()
    {
        if(_sleepButton is null||_sleepInfo is null)return;
        bool active=_sleepDeadline.HasValue;
        int seconds=active?Math.Max(0,(int)Math.Ceiling((_sleepDeadline!.Value-Stopwatch.GetTimestamp())/(double)Stopwatch.Frequency)):0;
        string time=$"{seconds/60:00}:{seconds%60:00}";
        _sleepButton.Content=active?time:"SLEEP";UpdateMode(_sleepButton,active);
        _sleepInfo.Text=active?$"ОСТАЛОСЬ  {time}":"ВЫКЛЮЧЕН";
        _sleepCancel.IsEnabled=active;
        AutomationProperties.SetName(_sleepButton,active?$"Таймер сна: осталось {seconds/60} минут":"Таймер сна выключен");
    }

    private static double[] NormalizeEq(double[]? source)
    {
        var result=new double[10];
        if(source is not {Length:10})return result;
        for(int i=0;i<10;i++)result[i]=double.IsFinite(source[i])?Math.Clamp(source[i],-EqLimit,EqLimit):0;
        return result;
    }

    private FrameworkElement BuildEqualizer()
    {
        var body=new StackPanel();
        var header=new Grid{Margin=new Thickness(0,0,0,7)};
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var labels=new StackPanel();
        labels.Children.Add(Txt("Эквалайзер",18,TextInk,FontWeights.SemiBold));
        var spec=Mono("10 BAND / ±6 dB / LOCAL DSP",10,DisplayDim);spec.Margin=new Thickness(0,3,0,0);labels.Children.Add(spec);
        header.Children.Add(labels);
        var close=Btn("×",()=>{_eqOpen=false;RefreshEqualizerVisibility();},"Закрыть эквалайзер");
        close.MinWidth=30;close.Padding=new Thickness(5,2,5,2);close.FontSize=19;Grid.SetColumn(close,1);header.Children.Add(close);body.Children.Add(header);

        var filterRow=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,9)};
        var presetLabel=Mono("PRESET",10,Dim);presetLabel.VerticalAlignment=VerticalAlignment.Center;presetLabel.Margin=new Thickness(0,0,8,0);filterRow.Children.Add(presetLabel);
        foreach(var preset in new (string Title,double[] Gains)[]{
            ("Сброс",new double[10]),("Тёплый",new double[]{2,3,2,1,0,0,-1,-1,-1,-1}),
            ("Бас",new double[]{4,4,3,1,0,0,0,0,1,1}),
            ("Голос",new double[]{-3,-2,-1,0,1,2,3,2,0,-1})})
        {
            var button=Btn(preset.Title,()=>ApplyEqPreset(preset.Gains),"Применить профиль ко всем десяти полосам");
            button.Padding=new Thickness(9,4,9,4);button.MinHeight=26;button.Margin=new Thickness(0,0,4,0);filterRow.Children.Add(button);
        }
        body.Children.Add(filterRow);

        var display=new Grid{Background=Ink("#14110D"),Margin=new Thickness(0,0,0,8)};
        display.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(23)});
        display.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var scale=new StackPanel{Height=100,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,22,0,0)};
        scale.Children.Add(Mono("+6",9,DisplayDim));var zero=Mono(" 0",9,DisplayDim);zero.Margin=new Thickness(0,31,0,0);scale.Children.Add(zero);
        var minus=Mono("−6",9,DisplayDim);minus.Margin=new Thickness(0,31,0,0);scale.Children.Add(minus);display.Children.Add(scale);
        var bands=new UniformGrid{Rows=1,Columns=10};var vertical=MakeEqualizerSliderStyle();
        for(int i=0;i<10;i++)
        {
            int band=i;var stack=new StackPanel{HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,5,0,4)};
            _eqValues[i]=Mono("0",10,DisplayInk);_eqValues[i].HorizontalAlignment=HorizontalAlignment.Center;stack.Children.Add(_eqValues[i]);
            var slider=new Slider{Style=vertical,Orientation=Orientation.Vertical,Minimum=-EqLimit,Maximum=EqLimit,
                Value=_eqGains[i],TickFrequency=.5,IsSnapToTickEnabled=true,SmallChange=.5,LargeChange=1,
                Height=102,Width=28,IsMoveToPointEnabled=true,HorizontalAlignment=HorizontalAlignment.Center,
                ToolTip=$"{EqBands[i]} Гц · усиление в дБ"};
            AutomationProperties.SetName(slider,$"Полоса {EqBands[i]} Гц, усиление в децибелах");
            _eqSliders[i]=slider;
            slider.ValueChanged+=(_,e)=>
            {
                if(_eqUpdating||_preview)return;
                _eqGains[band]=e.NewValue;UpdateEqValues();_audio.SetEqualizerGains((double[])_eqGains.Clone());MarkDirty();
            };
            stack.Children.Add(slider);
            var freq=Mono(EqBands[i],10,DisplayDim);freq.HorizontalAlignment=HorizontalAlignment.Center;freq.Margin=new Thickness(0,3,0,6);stack.Children.Add(freq);
            var channel=new Grid{Height=27,Width=20,Background=Ink("#221C14"),ClipToBounds=true,HorizontalAlignment=HorizontalAlignment.Center};
            _eqMeters[i]=new Border{Height=0,Background=Gold,VerticalAlignment=VerticalAlignment.Bottom};
            channel.Children.Add(_eqMeters[i]);stack.Children.Add(channel);bands.Children.Add(stack);
        }
        Grid.SetColumn(bands,1);display.Children.Add(bands);
        body.Children.Add(new Border{Background=Ink("#14110D"),BorderBrush=Ink("#4D3D2D"),BorderThickness=new Thickness(1),
            Padding=new Thickness(7,3,7,3),Child=display});
        var level=new Grid{Margin=new Thickness(0,0,0,6)};level.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});level.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var meterTitle=Mono("POST EQ / PEAK",10,DisplayDim);meterTitle.VerticalAlignment=VerticalAlignment.Center;meterTitle.Margin=new Thickness(0,0,8,0);level.Children.Add(meterTitle);
        var peakTrack=new Grid{Height=5,Background=Ink("#413224"),VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};
        _eqPeakScale=new ScaleTransform(0,1);_eqPeak=new Border{Background=Gold,RenderTransform=_eqPeakScale,RenderTransformOrigin=new Point(0,.5)};peakTrack.Children.Add(_eqPeak);
        Grid.SetColumn(peakTrack,1);level.Children.Add(peakTrack);body.Children.Add(level);
        _eqInfo=Txt("",11,Dim);_eqInfo.TextWrapping=TextWrapping.Wrap;body.Children.Add(_eqInfo);
        var scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var frame=Card(scroll,new Thickness(12),3);frame.Width=438;frame.HorizontalAlignment=HorizontalAlignment.Left;
        frame.VerticalAlignment=VerticalAlignment.Bottom;frame.Margin=new Thickness(20,0,0,174);
        _root.SizeChanged+=(_,e)=>frame.MaxHeight=Math.Max(170,e.NewSize.Height-218);
        frame.Visibility=Visibility.Collapsed;UpdateEqValues();return frame;
    }

    private void ApplyEqPreset(double[] values)
    {
        if(_preview)return;
        _eqGains=NormalizeEq(values);_eqUpdating=true;
        try{for(int i=0;i<10;i++)_eqSliders[i].Value=_eqGains[i];}
        finally{_eqUpdating=false;}
        UpdateEqValues();_audio.SetEqualizerGains((double[])_eqGains.Clone());MarkDirty();
    }

    private void UpdateEqValues()
    {
        for(int i=0;i<10;i++)
            if(_eqValues[i] is not null)_eqValues[i].Text=$"{_eqGains[i]:+0.#;-0.#;0}";
    }

    private void ToggleEqualizer()
    {
        if(_preview)return;
        if(_compact)ApplyCompact(false);
        _eqOpen=!_eqOpen;
        if(_eqOpen){_playlistOpen=false;_sleepOpen=false;RefreshSleepVisibility();RefreshPlaylistVisibility();}
        RefreshEqualizerVisibility();RefreshEqualizer();
    }

    private void RefreshEqualizerVisibility()
    {
        if(_eqPanel is null)return;
        bool visible=_eqOpen&&!_compact;_eqPanel.Visibility=visible?Visibility.Visible:Visibility.Collapsed;Active(_eqButton,visible);
    }

    private void RefreshEqualizer()
    {
        if(_eqPanel is null||!_eqOpen||_compact)return;
        bool local=_audio.Current?.IsStream==false;
        bool signal=local&&_audio.EqAvailable&&_audio.IsPlaying&&!_preview;
        var spectrum=signal?_audio.Spectrum:null;
        for(int i=0;i<10;i++)
        {
            double value=spectrum is {Length:10}&&double.IsFinite(spectrum[i])?Math.Clamp(spectrum[i],0,1):0;
            _eqMeters[i].Height=value*27;
        }
        double peak=signal&&double.IsFinite(_audio.Peak)?Math.Clamp(_audio.Peak,0,1):0;
        _eqPeakScale.ScaleX=peak;
        _eqInfo.Text=_audio.Current?.IsStream==true?"Интернет-радио: DSP недоступен · сохранённый профиль применяется к локальным файлам."
            :signal?"Реальный спектр после EQ, до регулятора громкости."
            :"DSP для локальных файлов · нет сигнала. Полосы можно настроить заранее.";
    }

    private static Style MakeEqualizerSliderStyle()=>(Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Slider}">
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="{x:Type Slider}">
              <Grid Background="Transparent">
                <Border Width="3" Background="#FF4D3C29" HorizontalAlignment="Center" Margin="0,4"/>
                <Border Height="1" Width="18" Background="#FF835B34" VerticalAlignment="Center"/>
                <Track x:Name="PART_Track" Orientation="Vertical" IsDirectionReversed="{TemplateBinding IsDirectionReversed}"
                       Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}"
                       Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
                  <Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                    <RepeatButton.Template><ControlTemplate TargetType="{x:Type RepeatButton}"><Grid Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                  </RepeatButton></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Width="18" Height="8" HorizontalAlignment="Center">
                    <Thumb.Template><ControlTemplate TargetType="{x:Type Thumb}">
                      <Border Background="#FFBB8243" BorderBrush="#FFF6AD55" BorderThickness="1" CornerRadius="1"/>
                    </ControlTemplate></Thumb.Template>
                  </Thumb></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                    <RepeatButton.Template><ControlTemplate TargetType="{x:Type RepeatButton}"><Grid Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                  </RepeatButton></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """);

    private FrameworkElement BuildPlaylist()
    {
        var body=new Grid();
        body.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        body.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        body.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        body.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});

        var head=new Grid{Margin=new Thickness(0,0,0,11)};
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var heading=new StackPanel();heading.Children.Add(Txt("Медиатека",18,TextInk,FontWeights.SemiBold));
        _playlistCount=Mono("",10,DisplayDim);_playlistCount.Margin=new Thickness(0,3,0,0);heading.Children.Add(_playlistCount);head.Children.Add(heading);
        var headActions=new StackPanel{Orientation=Orientation.Horizontal};
        var folder=Btn("+ Папка",AddFolderDialog,"Импортировать только аудио из выбранной папки, без подпапок");
        folder.Margin=new Thickness(0,0,5,0);headActions.Children.Add(folder);
        var close=Btn("×",()=>{_playlistOpen=false;RefreshPlaylistVisibility();},"Закрыть список");
        close.MinWidth=31;close.Padding=new Thickness(5,1,5,1);close.FontSize=19;headActions.Children.Add(close);
        Grid.SetColumn(headActions,1);head.Children.Add(headActions);body.Children.Add(head);

        var filterBox=new StackPanel{Margin=new Thickness(0,0,0,9)};
        var search=new Grid();_searchBox=InputBox();_searchBox.MaxLength=160;_searchBox.ToolTip="Поиск только по названию записи";
        _searchBox.Padding=new Thickness(9,5,9,5);search.Children.Add(_searchBox);
        _searchHint=Txt("Поиск по названию",12,Dim);_searchHint.IsHitTestVisible=false;
        _searchHint.VerticalAlignment=VerticalAlignment.Center;_searchHint.Margin=new Thickness(10,0,0,0);search.Children.Add(_searchHint);filterBox.Children.Add(search);
        var filters=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,7,0,0)};
        _allFilter=Btn("Все",()=>SetQueueFilter(false),"Весь плейлист");
        _allFilter.Padding=new Thickness(13,5,13,5);filters.Children.Add(_allFilter);
        _favoriteFilter=Btn("★ Избранное",()=>SetQueueFilter(true),"Показать только избранное");
        _favoriteFilter.Margin=new Thickness(5,0,0,0);_favoriteFilter.Padding=new Thickness(13,5,13,5);filters.Children.Add(_favoriteFilter);
        filterBox.Children.Add(filters);Grid.SetRow(filterBox,1);body.Children.Add(filterBox);

        var listArea=new Grid();_playlist=new ListBox{Background=Brushes.Transparent,BorderThickness=new Thickness(0),Foreground=TextInk,ItemContainerStyle=_itemStyle,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        ScrollViewer.SetHorizontalScrollBarVisibility(_playlist,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_playlist,ScrollBarVisibility.Auto);
        // Click selects a row for queue editing only. Transport remains independent.
        _playlist.SelectionChanged+=(_,_)=>
        {
            if(_syncing)return;
            _selectedQueue=(_playlist.SelectedItem as ListBoxItem)?.Tag as QueueKey;
            RefreshQueueActions();
        };
        _playlist.MouseDoubleClick+=(_,e)=>
        {
            if(_preview)return;
            if(e.OriginalSource is DependencyObject d&&ItemsControl.ContainerFromElement(_playlist,d) is ListBoxItem item
                && item.Tag is QueueKey key)
            {
                int i=FindQueueIndex(key);if(i>=0)_audio.Select(i,play:true);
            }
        };
        listArea.Children.Add(_playlist);
        _playlistEmpty=Txt("Пока пусто.\nДобавь музыку или свою станцию.",13,Dim);
        _playlistEmpty.TextAlignment=TextAlignment.Center;_playlistEmpty.VerticalAlignment=VerticalAlignment.Center;
        _playlistEmpty.HorizontalAlignment=HorizontalAlignment.Center;_playlistEmpty.LineHeight=20;_playlistEmpty.IsHitTestVisible=false;
        listArea.Children.Add(_playlistEmpty);Grid.SetRow(listArea,2);body.Children.Add(listArea);

        var footer=new StackPanel{Margin=new Thickness(0,9,0,0)};
        var buttons=new StackPanel{Orientation=Orientation.Horizontal};
        _queuePlay=Btn("▶",PlaySelectedQueue,"Явно включить выбранную запись");_queuePlay.MinWidth=34;_queuePlay.Padding=new Thickness(7,6,7,6);buttons.Children.Add(_queuePlay);
        _queueFavorite=Btn("☆",ToggleSelectedFavorite,"Избранное для выбранной записи");_queueFavorite.MinWidth=34;_queueFavorite.FontSize=16;_queueFavorite.Padding=new Thickness(7,4,7,4);_queueFavorite.Margin=new Thickness(4,0,0,0);buttons.Children.Add(_queueFavorite);
        _queueUp=Btn("↑",()=>MoveSelectedQueue(-1),"Переместить выше в полном списке");_queueUp.MinWidth=34;_queueUp.Padding=new Thickness(7,6,7,6);_queueUp.Margin=new Thickness(4,0,0,0);buttons.Children.Add(_queueUp);
        _queueDown=Btn("↓",()=>MoveSelectedQueue(1),"Переместить ниже в полном списке");_queueDown.MinWidth=34;_queueDown.Padding=new Thickness(7,6,7,6);_queueDown.Margin=new Thickness(4,0,0,0);buttons.Children.Add(_queueDown);
        _queueRemove=Btn("Удалить",RemoveSelectedQueue,"Убрать выбранную запись из плейлиста, не удаляя файл");
        _queueRemove.Margin=new Thickness(4,0,0,0);buttons.Children.Add(_queueRemove);footer.Children.Add(buttons);
        _queueHint=Txt("",10,Dim);_queueHint.TextWrapping=TextWrapping.Wrap;_queueHint.Margin=new Thickness(2,7,0,0);footer.Children.Add(_queueHint);
        Grid.SetRow(footer,3);body.Children.Add(footer);
        _searchBox.TextChanged+=(_,_)=>{_searchHint.Visibility=string.IsNullOrEmpty(_searchBox.Text)?Visibility.Visible:Visibility.Collapsed;InvalidateQueue();};

        var card=Card(body,new Thickness(12),3);card.Width=344;card.Height=440;
        card.VerticalAlignment=VerticalAlignment.Bottom;card.HorizontalAlignment=HorizontalAlignment.Right;
        card.Margin=new Thickness(0,0,20,174);card.Visibility=Visibility.Collapsed;
        _root.SizeChanged+=(_,e)=>{card.Height=Math.Clamp(e.NewSize.Height-238,218,440);};
        return card;
    }


    private void RefreshTransport()
    {
        if(_root is null||_playlist is null)return;
        _syncing=true;
        try
        {
            _time.Text=DateTime.Now.ToString("HH:mm");
            var item=_audio.Current;
            _current.Text=item is null?"Добавить музыку или радио":DisplayTitle(item);
            _source.Text=item is null?"SOURCE / —":item.IsStream?"SOURCE / NET RADIO":_previewPlaylist?"SOURCE / TEST AUDIO":"SOURCE / LOCAL";
            _status.Text=_audio.Status.ToUpperInvariant();_status.Foreground=_audio.IsPlaying?DisplayInk:DisplayDim;
            _play.Content=_audio.IsPlaying?"Ⅱ":"▶";_play.IsEnabled=_previous.IsEnabled=_next.IsEnabled=_audio.Tracks.Count>0;
            _star.IsEnabled=item is not null;bool favorite=item is not null&&IsFavorite(item);_star.Content=favorite?"★":"☆";Active(_star,favorite);
            var duration=_audio.Duration;var position=_audio.Position;bool canSeek=item?.IsStream==false&&duration>TimeSpan.Zero;
            _seek.IsEnabled=canSeek;if(!_seek.IsMouseCaptureWithin)_seek.Value=canSeek?Math.Clamp(position.TotalSeconds/duration.TotalSeconds,0,1):0;
            _elapsed.Text=item?.IsStream==true?(_audio.IsPlaying&&_audio.Status=="Станция в эфире"?"LIVE":"—"):ClockText(position);_duration.Text=canSeek?"−"+ClockText(duration>position?duration-position:TimeSpan.Zero):"—";
            if(!_volume.IsMouseCaptureWithin)_volume.Value=_audio.Volume;RefreshVolumeDial();
            RefreshAtmosphere();
            Active(_ambienceButton,_ambience.Enabled);_ambienceButton.Content=_ambience.Enabled?"Фон · вкл.":"Фон · выкл.";
            Active(_showPlaylist,_playlistOpen);_compactButton.Content=_compact?"Развернуть":"Компактно";RefreshTracks();RefreshEqualizer();RefreshModes();
        }
        finally{_syncing=false;}
    }

    private static QueueKey KeyOf(RadioTrack t)=>new(t.Source,t.IsStream);
    private static bool SameKey(QueueKey? a,QueueKey? b)=>a is not null&&b is not null&&a.IsStream==b.IsStream
        &&string.Equals(a.Source,b.Source,a.IsStream?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase);
    private int FindQueueIndex(QueueKey? key)
    {
        if(key is null)return -1;
        var tracks=_audio.Tracks;
        for(int i=0;i<tracks.Count;i++)if(SameKey(key,KeyOf(tracks[i])))return i;
        return -1;
    }
    private int SelectedQueueIndex()=>FindQueueIndex((_playlist.SelectedItem as ListBoxItem)?.Tag as QueueKey);
    private string DisplayTitle(RadioTrack track)
    {
        if(_previewPlaylist&&!track.IsStream)
        {
            string file=Path.GetFileName(track.Source);
            if(string.Equals(file,"rain.wav",StringComparison.OrdinalIgnoreCase))return "Дождь — тестовый фон";
            if(string.Equals(file,"traffic.wav",StringComparison.OrdinalIgnoreCase))return "Дорога — тестовый фон";
        }
        return track.Title;
    }
    private bool IsQueueFiltered=>_favoritesOnly||!string.IsNullOrWhiteSpace(_searchBox.Text);
    private void InvalidateQueue(){_listCount=-1;RefreshTransport();}
    private void SetQueueFilter(bool favorites){_favoritesOnly=favorites;InvalidateQueue();}

    private void RefreshTracks()
    {
        var tracks=_audio.Tracks;
        if(_listCount!=tracks.Count)
        {
            _listCount=tracks.Count;_playlist.Items.Clear();_queueStates.Clear();
            string query=_searchBox.Text.Trim();int selected=-1,shown=0;
            for(int i=0;i<tracks.Count;i++)
            {
                var t=tracks[i];var key=KeyOf(t);string titleText=DisplayTitle(t);bool favorite=IsFavorite(t);
                if((_favoritesOnly&&!favorite)||(query.Length>0&&!titleText.Contains(query,StringComparison.OrdinalIgnoreCase)))continue;
                var row=new Grid{Margin=new Thickness(2,1,2,1)};
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                var code=Mono($"{i+1:00}",10,Dim);code.Width=26;code.Margin=new Thickness(0,0,6,0);code.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(code);
                var detail=new StackPanel();var title=Txt(titleText,13,TextInk,FontWeights.Normal);title.TextTrimming=TextTrimming.CharacterEllipsis;detail.Children.Add(title);
                var state=Mono(t.IsStream?"СТАНЦИЯ":"ФАЙЛ",9,Dim);state.TextTrimming=TextTrimming.CharacterEllipsis;detail.Children.Add(state);
                Grid.SetColumn(detail,1);row.Children.Add(detail);
                if(favorite){var star=Txt("★",13,Gold);star.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(star,2);row.Children.Add(star);}
                _queueStates.Add((key,state));
                if(SameKey(key,_selectedQueue))selected=shown;
                _playlist.Items.Add(new ListBoxItem{Tag=key,Content=row,Style=_itemStyle,HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=titleText});shown++;
            }
            _playlist.SelectedIndex=selected;
            _playlistCount.Text=IsQueueFiltered?$"{shown} из {tracks.Count} источников":$"{tracks.Count} источников · очередь";
            _playlistEmpty.Text=tracks.Count==0?"Пока пусто.\nДобавь музыку или свою станцию.":"Нет записей по запросу.\nИзмени поиск или фильтр.";
            _playlistEmpty.Visibility=shown==0?Visibility.Visible:Visibility.Collapsed;
        }

        // Do not move the editing selection when playback/selection changes elsewhere.
        var current=_audio.Current is { } track?KeyOf(track):null;
        foreach(var row in _queueStates)
        {
            string kind=row.Key.IsStream?"СТАНЦИЯ":"ФАЙЛ";
            bool isCurrent=SameKey(row.Key,current);
            if(isCurrent)
            {
                if(!row.Key.IsStream&&_audio.Status=="Файл больше не доступен")
                    row.State.Text=kind+"  ·  НЕДОСТУПЕН";
                else if(_audio.IsPlaying)
                    row.State.Text=kind+(_audio.Status=="Воспроизведение"||_audio.Status=="Станция в эфире"?"  ·  ИГРАЕТ":"  ·  ПОДКЛЮЧЕНИЕ");
                else row.State.Text=kind+"  ·  ТЕКУЩИЙ";
                row.State.Foreground=Gold;
            }
            else{row.State.Text=kind;row.State.Foreground=Dim;}
        }
        Active(_allFilter,!_favoritesOnly);Active(_favoriteFilter,_favoritesOnly);RefreshQueueActions();
    }
    private void RefreshQueueActions()
    {
        int i=SelectedQueueIndex();bool selected=i>=0;
        _queuePlay.IsEnabled=selected;_queueFavorite.IsEnabled=selected;_queueRemove.IsEnabled=selected;
        bool reorder=selected&&!IsQueueFiltered;
        _queueUp.IsEnabled=reorder&&i>0;_queueDown.IsEnabled=reorder&&i<_audio.Tracks.Count-1;
        bool favorite=selected&&IsFavorite(_audio.Tracks[i]);_queueFavorite.Content=favorite?"★":"☆";Active(_queueFavorite,favorite);
        _queueHint.Text=IsQueueFiltered?"Порядок меняется только во всём списке.":"Клик — выбор, двойной клик — играть.";
    }
    private void PlaySelectedQueue()
    {
        if(_preview)return;int i=SelectedQueueIndex();if(i>=0)_audio.Select(i,play:true);
    }
    private void ToggleSelectedFavorite()
    {
        if(_preview)return;int i=SelectedQueueIndex();if(i>=0)ToggleFavorite(_audio.Tracks[i]);
    }
    private void MoveSelectedQueue(int delta)
    {
        if(_preview||IsQueueFiltered)return;
        int from=SelectedQueueIndex(),to=from+delta;
        if(from<0||to<0||to>=_audio.Tracks.Count)return;
        _listCount=-1;
        if(_audio.Move(from,to)){MarkDirty();SetNotice("Порядок очереди изменён");}
        InvalidateQueue();
    }
    private void RemoveSelectedQueue()
    {
        if(_preview)return;int i=SelectedQueueIndex();if(i<0)return;
        var track=_audio.Tracks[i];var key=KeyOf(track);
        if(i==_audio.CurrentIndex&&_audio.IsPlaying)
        {
            if(MessageBox.Show(this,$"Убрать «{DisplayTitle(track)}» из очереди и остановить эту запись?\nФайл или источник не будут удалены.","Очередь",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            i=FindQueueIndex(key);if(i<0)return;
        }
        _listCount=-1;_selectedQueue=null;
        if(_audio.RemoveAt(i))
        {
            _favorites.RemoveWhere(source=>!_audio.Tracks.Any(t=>string.Equals(t.Source,source,t.IsStream?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase)));
            MarkDirty();SetNotice("Запись убрана из очереди · файл не изменён");
        }
        InvalidateQueue();
    }

    private void TogglePlaylist()
    {
        if(_compact)ApplyCompact(false);_playlistOpen=!_playlistOpen;
        if(_playlistOpen){_eqOpen=false;RefreshEqualizerVisibility();}
        RefreshPlaylistVisibility();
    }
    private void RefreshPlaylistVisibility()
    {
        _playlistPanel.Visibility=_playlistOpen&&!_compact?Visibility.Visible:Visibility.Collapsed;Active(_showPlaylist,_playlistOpen&&!_compact);
        if(_playlistOpen&&!_compact){if(_eqOpen){_eqOpen=false;RefreshEqualizerVisibility();}if(_sleepOpen){_sleepOpen=false;RefreshSleepVisibility();}}
    }
    private bool IsFavorite(RadioTrack t)=>_favorites.Contains(t.Source)||(!t.IsStream&&_favorites.Any(k=>string.Equals(k,t.Source,StringComparison.OrdinalIgnoreCase)));
    private void ToggleFavorite()
    {
        if(_preview||_audio.Current is not { } track)return;
        ToggleFavorite(track);
    }
    private void ToggleFavorite(RadioTrack track)
    {
        if(IsFavorite(track))
        {
            _favorites.RemoveWhere(k=>track.IsStream?string.Equals(k,track.Source,StringComparison.Ordinal):string.Equals(k,track.Source,StringComparison.OrdinalIgnoreCase));SetNotice("Убрано из избранного");
        }
        else{_favorites.Add(track.Source);SetNotice("Добавлено в избранное");}
        _listCount=-1;MarkDirty();RefreshTransport();
    }

    private void AddFilesDialog()
    {
        if(_preview)return;
        var dialog=new OpenFileDialog{Title="Добавить музыку",Multiselect=true,CheckFileExists=true,
            Filter="Аудиофайлы|*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac;*.ogg;*.opus;*.aif;*.aiff;*.m4b"};
        if(dialog.ShowDialog(this)!=true)return;
        var files=new List<string>();int available=Math.Max(0,500-_audio.Tracks.Count(t=>!t.IsStream));
        foreach(var name in dialog.FileNames){if(files.Count>=available)break;if(RadioSettings.TryNormalizeLocalFile(name,out string path))files.Add(path);}
        if(files.Count==0){SetNotice("Новых допустимых аудиофайлов нет");return;}
        int before=_audio.Tracks.Count;
        _audio.AddFiles(files);
        if(_audio.Tracks.Count>before)MarkDirty();
        if(!_compact){_playlistOpen=true;RefreshPlaylistVisibility();}
    }
    private void AddFolderDialog()
    {
        if(_preview)return;
        int capacity=Math.Max(0,500-_audio.Tracks.Count(t=>!t.IsStream));
        if(capacity==0){SetNotice("Предел локального плейлиста — 500 записей");return;}
        var dialog=new OpenFolderDialog{Title="Импорт локальной папки (без подпапок)",Multiselect=false};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            string folder=Path.GetFullPath(dialog.FolderName);
            if(folder.Length<3||!char.IsAsciiLetter(folder[0])||folder[1]!=':'||
                !Directory.Exists(folder)||new DriveInfo(Path.GetPathRoot(folder)!).DriveType==DriveType.Network||
                (File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
            {SetNotice("Выбери обычную локальную папку");return;}
            var known=new HashSet<string>(_audio.Tracks.Where(t=>!t.IsStream).Select(t=>t.Source),StringComparer.OrdinalIgnoreCase);
            var options=new EnumerationOptions{RecurseSubdirectories=false,IgnoreInaccessible=true,
                AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden};
            var candidates=new List<string>();
            int checkedFiles=0;bool capped=false;
            foreach(string name in Directory.EnumerateFiles(folder,"*",options))
            {
                if(++checkedFiles>5000){capped=true;break;}
                if(RadioSettings.TryNormalizeLocalFile(name,out string path)&&known.Add(path))candidates.Add(path);
            }
            var files=candidates.OrderBy(p=>Path.GetFileName(p),StringComparer.OrdinalIgnoreCase).Take(capacity).ToArray();
            int before=_audio.Tracks.Count;
            _audio.AddFiles(files);
            int added=_audio.Tracks.Count-before;
            if(added>0)MarkDirty();
            SetNotice(added>0?$"Из папки добавлено: {added}"+(capped?" · просмотр ограничен 5000 файлами":""):
                "В папке нет новых допустимых аудиофайлов"+(capped?" среди первых 5000":""));
            if(!_compact){_playlistOpen=true;RefreshPlaylistVisibility();}
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {SetNotice("Не удалось прочитать выбранную папку");}
    }
    private void AddStationDialog()
    {
        if(_preview)return;
        if(_audio.Tracks.Count(t=>t.IsStream)>=100){SetNotice("Достигнут предел списка станций");return;}
        var dialog=new Window{Title="Новая радиостанция",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=440,Height=330,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Background=Back,Foreground=TextInk,FontFamily=FontFamily,FontSize=13};
        var c=new StackPanel{Margin=new Thickness(20)};c.Children.Add(Txt("Добавить станцию",20,TextInk,FontWeights.SemiBold));
        var info=Txt("Укажи свою прямую ссылку. Подключение только по кнопке Play.",12,Dim);info.TextWrapping=TextWrapping.Wrap;info.Margin=new Thickness(0,6,0,12);c.Children.Add(info);
        c.Children.Add(Txt("Название",11,Dim,FontWeights.SemiBold));var title=InputBox();title.MaxLength=120;title.Margin=new Thickness(0,4,0,8);c.Children.Add(title);
        c.Children.Add(Txt("Ссылка HTTP(S)",11,Dim,FontWeights.SemiBold));var address=InputBox();address.MaxLength=2048;address.Margin=new Thickness(0,4,0,5);c.Children.Add(address);
        var error=Txt("",11,Gold);error.TextWrapping=TextWrapping.Wrap;error.MinHeight=20;c.Children.Add(error);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        var cancel=Btn("Отмена",()=>dialog.DialogResult=false);cancel.IsCancel=true;actions.Children.Add(cancel);
        var add=Btn("Добавить",()=>
        {
            if(!RadioSettings.TryNormalizeStationUrl(address.Text,out string normalized)){error.Text="Нужна прямая ссылка HTTP(S), без учётных данных.";return;}
            if(!_audio.AddStream(title.Text,normalized)){error.Text=_audio.Status;return;}
            MarkDirty();dialog.DialogResult=true;
        });add.IsDefault=true;add.Margin=new Thickness(6,0,0,0);add.Background=GoldDark;add.Foreground=Gold;
        actions.Children.Add(add);c.Children.Add(actions);dialog.Content=c;
        if(dialog.ShowDialog()==true&&!_compact){_playlistOpen=true;RefreshPlaylistVisibility();}
    }
    private static TextBox InputBox()=>new(){Background=Soft,Foreground=TextInk,BorderBrush=Edge,BorderThickness=new Thickness(1),
        Padding=new Thickness(8,5,8,5),CaretBrush=Gold,SelectionBrush=GoldDark,FontSize=13,MinHeight=30};

    private static SceneChoice? FindScene(string? id)=>Scenes.FirstOrDefault(x=>string.Equals(x.Id,id,StringComparison.Ordinal));
    private static double Clamp01(double value,double fallback)=>double.IsFinite(value)?Math.Clamp(value,0,1):fallback;
    private void SetScene(string id)
    {
        if(_preview)return;
        var chosen=FindScene(id);
        if(chosen is null)return;
        if(chosen.Id==_currentScene.Id&&_sceneImage.Source!=null){ReturnRoute();return;}
        var art=LoadCockpit(chosen);
        if(art is null){SetNotice("Локация пока недоступна · изображение не найдено");_scenePopup.IsOpen=false;return;}
        _explicitLocalVideo=null;_sceneImage.Source=art;_currentScene=chosen;
        _rain.SnowMode=chosen.Snow;_rain.TrafficIntensity=chosen.Traffic;_rain.WindshieldBottom=chosen.GlassBottom;_rain.WindshieldLeftBottom=chosen.GlassLeft;
        _rain.RainIntensity=chosen.Precipitation;_rain.Wipers=false;
        _lastRain=Math.Max(.15,chosen.Precipitation);
        ApplySoundMix();_scenePopup.IsOpen=false;
        SyncVideoPlayback();MarkDirty();SetNotice($"Локация: {chosen.Title}");RefreshTransport();
    }
    private void SelectLocalVideo()
    {
        if(_preview||_closing)return;
        _scenePopup.IsOpen=false;
        var dialog=new OpenFileDialog{Title="Выбрать своё видео",Multiselect=false,CheckFileExists=true,
            CheckPathExists=true,Filter="Видео MP4 (*.mp4)|*.mp4",DefaultExt=".mp4",AddToRecent=false,RestoreDirectory=true};
        if(dialog.ShowDialog(this)!=true)return;
        _explicitLocalVideo=dialog.FileName;
        _motionRequested=true;
        _video.UpdateScene(_currentScene.Id,false);
        SyncVideoPlayback();RefreshTransport();
        SetNotice("Своё видео · без звука · только на этот сеанс");
    }
    private void ReturnRoute()
    {
        if(_preview||_closing)return;
        _scenePopup.IsOpen=false;
        if(_explicitLocalVideo is null)return;
        _explicitLocalVideo=null;
        SyncVideoPlayback();RefreshTransport();
        SetNotice($"Локация: {_currentScene.Title}");
    }
    private void ApplySoundMix()
    {
        // Sound knobs are independent of the visual intensity. The rain loop is
        // silent in the dry/winter scenes (and with rain explicitly switched off).
        _ambience.RainVolume=_currentScene.HasRain&&_rain.RainIntensity>.01?_rainSoundVolume:0;
        _ambience.TrafficVolume=_trafficVolume;
    }
    private void ToggleRain()
    {
        if(_currentScene.IsDry||_video.IsPlaying)return;
        if(_rain.RainIntensity>.01){_lastRain=_rain.RainIntensity;_rain.RainIntensity=0;}
        else _rain.RainIntensity=Math.Clamp(_lastRain,.15,1);
        ApplySoundMix();MarkDirty();RefreshTransport();
    }
    private void SyncVideoPlayback()
    {
        if(_video is null||_rain is null||_closing)return;
        // A preview never opens or decodes video: it is a deterministic static
        // fallback, and its status explicitly distinguishes it from live playback.
        bool active=!_preview&&_motionRequested&&IsLoaded&&IsVisible&&
            WindowState!=WindowState.Minimized&&!_compact;
        _video.UpdateScene(_currentScene.Id,active,_explicitLocalVideo);
        ApplyVideoPresentation();
    }
    private void ToggleVideo()
    {
        if(_preview||_closing||_compact)return;
        _motionRequested=!_motionRequested;
        SyncVideoPlayback();
        RefreshTransport();
    }
    private void ApplyVideoPresentation()
    {
        if(_closing||_rain is null||_video is null)return;
        bool playing=_video.IsPlaying;
        bool onScreen=!_preview&&IsLoaded&&IsVisible&&WindowState!=WindowState.Minimized&&!_compact;
        // The real footage already has its own lighting, traffic and weather.
        // Never paint animated artificial windshield effects over it.
        _rain.Visibility=playing?Visibility.Collapsed:Visibility.Visible;
        _rain.MotionEnabled=onScreen&&_motionRequested&&!playing;
        if(_motionButton is null)return;
        _motionButton.Content=_preview?"Кадр · просмотр":!_motionRequested?"Кадр":_video.State switch
        {
            VideoBackdrop.PlaybackState.Loading=>"Видео · …",
            VideoBackdrop.PlaybackState.Playing=>"Видео · цикл",
            VideoBackdrop.PlaybackState.Missing=>_explicitLocalVideo is null?"Фото · нет видео":"Фото · недоступно",
            VideoBackdrop.PlaybackState.Failed=>"Фото · сбой",
            _=>"Фото"
        };
        _motionButton.ToolTip=_preview?"Статичный кадр предпросмотра; видеодекодер не запущен."
            :!_motionRequested?"Статичный режим: видео и анимация остановлены. Нажми, чтобы включить движение."
            :_video.State switch
            {
                VideoBackdrop.PlaybackState.Playing=>"Локальный видеомаршрут без звука, повторяется по кругу. Нажми, чтобы остановить движение.",
                VideoBackdrop.PlaybackState.Missing=>_explicitLocalVideo is not null?"Выбранное видео недоступно или не является обычным локальным MP4. Выбери другое видео или верни маршрут.":"Для этого маршрута нет локального видеоклипа; показана иллюстрация с атмосферной анимацией. Нажми, чтобы остановить движение.",
                VideoBackdrop.PlaybackState.Failed=>"Видеоклип не декодируется; показана иллюстрация с атмосферной анимацией. Отключи и снова включи движение, чтобы повторить попытку.",
                _=>"Подготовка локального видео. Нажми, чтобы остановить движение."
            };
        Active(_motionButton,playing);
        if(_rainButton is not null)
        {
            bool oldSync=_syncing;
            _syncing=true;
            try { RefreshAtmosphere(); }
            finally { _syncing=oldSync; }
        }
    }
    private void RefreshAtmosphere()
    {
        bool bakedVideo=_video.IsPlaying;
        bool enabled=!_currentScene.IsDry&&!bakedVideo;
        bool ownVideo=_explicitLocalVideo is not null;
        _sceneButton.Content=ownVideo?"Своё видео ▾":_currentScene.Title+" ▾";
        _returnRouteButton.Visibility=ownVideo?Visibility.Visible:Visibility.Collapsed;
        Active(_customVideoButton,ownVideo);
        foreach(var option in _sceneOptions)Active(option.Value,!ownVideo&&option.Key==_currentScene.Id);
        if(!_rainAmount.IsMouseCaptureWithin)_rainAmount.Value=_rain.RainIntensity;
        _rainButton.IsEnabled=enabled;_wiperButton.IsEnabled=enabled;_rainAmount.IsEnabled=enabled;
        _rainButton.Content=_currentScene.IsDry?"Сухо":_rain.RainIntensity>.01?(_currentScene.Snow?"Снег":"Дождь"):"Без осадков";
        _precipLabel.Text=bakedVideo?"Погода в видеоклипе уже записана.":_currentScene.IsDry?"Сухой проспект · без осадков":$"Интенсивность · {_rain.RainIntensity*100:0}%";
        Active(_rainButton,_rain.RainIntensity>.01);Active(_wiperButton,_rain.Wipers);
        if(!_rainSound.IsMouseCaptureWithin)_rainSound.Value=_rainSoundVolume;
        if(!_trafficSound.IsMouseCaptureWithin)_trafficSound.Value=_trafficVolume;
        _rainSoundLabel.Text=$"Дождь  ·  {_rainSoundVolume*100:0}%";
        _trafficSoundLabel.Text=$"Дорога  ·  {_trafficVolume*100:0}%";
        _soundHint.Text=_currentScene.HasRain
            ?"Звук дождя работает при включённых осадках."
            :"Дождь в этой локации выключен; его громкость сохранена.";
    }
    private void ApplyCompact(bool compact,bool initial=false)
    {
        if(_preview)compact=_previewCompact;if(!initial&&_compact==compact)return;
        if(compact)
        {
            if(!initial){_restoreMax=WindowState==WindowState.Maximized;var restored=RestoreBounds;_fullWidth=restored.Width>800?restored.Width:Math.Max(800,Width);_fullHeight=restored.Height>480?restored.Height:Math.Max(480,Height);WindowState=WindowState.Normal;}
            MinWidth=690;MinHeight=245;Width=790;Height=270;_playlistOpen=false;_eqOpen=false;_sleepOpen=false;
        }
        else if(!initial){MinWidth=800;MinHeight=480;Width=Math.Max(MinWidth,_fullWidth);Height=Math.Max(MinHeight,_fullHeight);if(_restoreMax)WindowState=WindowState.Maximized;}
        _compact=compact;_scene.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        _brandSub.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        _motionButton.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        SyncVideoPlayback();
        _scenePopup.IsOpen=false;_mixPopup.IsOpen=false;
        _root.Background=compact?Gradient("#252628","#101112",90):Back;
        RefreshPlaylistVisibility();RefreshEqualizerVisibility();RefreshSleepVisibility();if(!initial)MarkDirty();RefreshTransport();
    }

    private void MarkDirty()
    {
        if(_preview)return;_dirty=true;_saveTimer.Stop();_saveTimer.Start();
    }
    private void SaveSettings(bool explicitRequest)
    {
        if(_preview||(!_dirty&&!explicitRequest))return;
        try
        {
            var next=new RadioSettings{Volume=_audio.Volume,RainIntensity=_rain.RainIntensity,Wipers=_rain.Wipers,Compact=_compact,
                SceneId=_currentScene.Id,RainSoundVolume=_rainSoundVolume,TrafficVolume=_trafficVolume,
                LocalFiles=_audio.Tracks.Where(t=>!t.IsStream).Select(t=>t.Source).ToList(),
                Stations=_audio.Tracks.Where(t=>t.IsStream).Select(t=>new StationSetting(t.Title,t.Source)).ToList(),
                QueueOrder=_audio.Tracks.Select(t=>t.Source).ToList(),EqualizerGains=(double[])_eqGains.Clone(),
                Shuffle=_audio.Shuffle,RepeatMode=NormalizeRepeat(_audio.RepeatMode),
                Favorites=new HashSet<string>(_audio.Tracks.Where(IsFavorite).Select(t=>t.Source),StringComparer.Ordinal)};
            bool saved=next.Save();if(saved)_dirty=false;if(explicitRequest||!saved)SetNotice(saved?"Настройки сохранены локально":"Не удалось сохранить настройки");
        }
        catch{SetNotice("Не удалось сохранить настройки");}
    }
    private void SetNotice(string message)
    {
        if(_notice is null)return;_notice.Text=message;_notice.Visibility=string.IsNullOrEmpty(message)?Visibility.Collapsed:Visibility.Visible;
    }
    private void OnKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.S&&(Keyboard.Modifiers&ModifierKeys.Control)!=0){SaveSettings(true);e.Handled=true;}
        else if(e.Key==Key.Escape&&(_scenePopup.IsOpen||_mixPopup.IsOpen)){_scenePopup.IsOpen=false;_mixPopup.IsOpen=false;e.Handled=true;}
        else if(e.Key==Key.Escape&&_sleepOpen){_sleepOpen=false;RefreshSleepVisibility();e.Handled=true;}
        else if(e.Key==Key.Escape&&_eqOpen){_eqOpen=false;RefreshEqualizerVisibility();e.Handled=true;}
        else if(e.Key==Key.Escape&&_playlistOpen){_playlistOpen=false;RefreshPlaylistVisibility();e.Handled=true;}
        else if(e.Key==Key.Space&&Keyboard.FocusedElement is not Button&&Keyboard.FocusedElement is not Slider&&Keyboard.FocusedElement is not Thumb&&Keyboard.FocusedElement is not ListBoxItem&&Keyboard.FocusedElement is not ListBox&&Keyboard.FocusedElement is not TextBox){_audio.Toggle();e.Handled=true;}
    }
    private static BitmapImage? LoadCockpit(SceneChoice scene)
    {
        try
        {
            // SceneChoice is resolved only from the fixed app-owned list above.
            string path=Path.Combine(AppContext.BaseDirectory,"assets",scene.Asset);if(!File.Exists(path))return null;
            var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.UriSource=new Uri(path,UriKind.Absolute);bitmap.EndInit();bitmap.Freeze();return bitmap;
        }
        catch{return null;}
    }
    private static string ClockText(TimeSpan value)=>value.TotalHours>=1?$"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}":$"{Math.Max(0,(int)value.TotalMinutes)}:{value.Seconds:00}";
    private Button Btn(string label,Action action,string? tooltip=null){var b=new Button{Content=label,Style=_buttonStyle,ToolTip=tooltip};b.Click+=(_,_)=>action();return b;}
    private Slider SliderControl(double min,double max,double value,string tip)=>new(){Style=_sliderStyle,Minimum=min,Maximum=max,Value=Math.Clamp(value,min,max),SmallChange=(max-min)/50,LargeChange=(max-min)/10,IsMoveToPointEnabled=true,ToolTip=tip,VerticalAlignment=VerticalAlignment.Center};
    private static TextBlock Txt(string text,double size,Brush ink,FontWeight? weight=null)=>new(){Text=text,FontSize=size,Foreground=ink,FontWeight=weight??FontWeights.Normal};
    private static TextBlock Mono(string text,double size,Brush ink)=>new(){Text=text,FontSize=size,Foreground=ink,FontFamily=MonoFace,FontWeight=FontWeights.Normal};
    private static Border Card(UIElement child,Thickness padding,double radius=3)=>new(){Background=PanelBrush,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(radius),Padding=padding,Child=child};
    private static void Active(Button button,bool active){button.Background=active?GoldDark:Soft;button.Foreground=active?Gold:TextInk;}

    private static Style MakeButtonStyle()=>(Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Button}">
          <Setter Property="Background" Value="#FF292A2C"/><Setter Property="Foreground" Value="#FFDDDAD3"/>
          <Setter Property="BorderBrush" Value="#FF3B3D40"/><Setter Property="BorderThickness" Value="1"/>
          <Setter Property="Padding" Value="9,5"/><Setter Property="MinHeight" Value="30"/>
          <Setter Property="FontSize" Value="12"/><Setter Property="FontWeight" Value="SemiBold"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="{x:Type Button}">
              <Border x:Name="Frame" Background="{TemplateBinding Background}"
                BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"
                CornerRadius="2" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Frame" Property="BorderBrush" Value="#FFF6AD55"/></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="Frame" Property="Opacity" Value=".72"/></Trigger>
                <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Frame" Property="Opacity" Value=".37"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """);
    private static Style MakeSliderStyle()=>(Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Slider}">
          <Setter Property="Height" Value="18"/><Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="{x:Type Slider}">
              <Grid x:Name="SliderRoot" Background="Transparent">
                <Border Height="3" Background="#FF3B352D" VerticalAlignment="Center"/>
                <Track x:Name="PART_Track" IsDirectionReversed="{TemplateBinding IsDirectionReversed}" Minimum="{TemplateBinding Minimum}"
                  Maximum="{TemplateBinding Maximum}" Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
                  <Track.DecreaseRepeatButton>
                    <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                      <RepeatButton.Template><ControlTemplate TargetType="{x:Type RepeatButton}"><Grid Background="Transparent">
                        <Border Background="#FFCA8B43" Height="3" VerticalAlignment="Center"/>
                      </Grid></ControlTemplate></RepeatButton.Template>
                    </RepeatButton>
                  </Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Width="7" Height="13" VerticalAlignment="Center">
                    <Thumb.Template><ControlTemplate TargetType="{x:Type Thumb}"><Border Background="#FFF6AD55" BorderBrush="#FFE1C090" BorderThickness="1" CornerRadius="1"/></ControlTemplate></Thumb.Template>
                  </Thumb></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                    <RepeatButton.Template><ControlTemplate TargetType="{x:Type RepeatButton}"><Grid Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                  </RepeatButton></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
              <ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter TargetName="SliderRoot" Property="Opacity" Value=".36"/></Trigger></ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """);
    private static Style MakeItemStyle()=>(Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ListBoxItem}">
          <Setter Property="Foreground" Value="#FFDDDAD3"/><Setter Property="Padding" Value="7,6"/>
          <Setter Property="Margin" Value="0"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="{x:Type ListBoxItem}">
              <Border x:Name="Row" Background="#0018191B" BorderBrush="#FF333438" BorderThickness="0,0,0,1" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Row" Property="Background" Value="#FF292A2C"/></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Row" Property="Background" Value="#FF3A2B1D"/><Setter TargetName="Row" Property="BorderBrush" Value="#FF755332"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """);

    private static Brush Ink(string value){var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)!);b.Freeze();return b;}
    private static Brush Gradient(string a,string b,double angle)=>new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a)!,(Color)ColorConverter.ConvertFromString(b)!,angle);
}
