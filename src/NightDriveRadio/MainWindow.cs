using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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
    private static readonly Brush Back=Ink("#09131B"), PanelBrush=Ink("#E9101B24"),
        Soft=Ink("#E423333D"), Edge=Ink("#3D4D54"), TextInk=Ink("#F0EFEA"),
        Dim=Ink("#9EAEB5"), Gold=Ink("#F5BA7A"), GoldDark=Ink("#58412C");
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
    private readonly bool _previewPlaylist;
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
    private bool _syncing,_dirty,_compact,_playlistOpen,_restoreMax;
    private int _listCount=-1;
    private double _lastRain=.4,_fullWidth=1280,_fullHeight=790;

    public MainWindow(bool preview=false,string? previewScene=null,bool previewPlaylist=false)
    {
        _preview=preview;_previewScene=previewScene;_previewPlaylist=preview&&previewPlaylist;
        Title="Night Drive Radio · ночной эфир";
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
        _clock.Tick+=(_,_)=>{if(IsVisible&&WindowState!=WindowState.Minimized)RefreshTransport();};
        _saveTimer=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(650)};
        _saveTimer.Tick+=(_,_)=>{_saveTimer.Stop();SaveSettings(false);};
        BuildContent();
        _audio.Changed+=(_,_)=>RefreshTransport();
        _playlistOpen=_previewPlaylist;
        ApplyCompact(!preview&&_loaded.Compact,initial:true);
        RefreshTransport();
        Loaded+=(_,_)=>{if(!_preview)_clock.Start();};
        Closed+=(_,_)=>{_scenePopup.IsOpen=false;_mixPopup.IsOpen=false;_clock.Stop();_saveTimer.Stop();if(_dirty&&!_preview)SaveSettings(false);_audio.Dispose();_ambience.Dispose();};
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
        bool restored=!_preview&&string.Equals(_currentScene.Id,_loaded.SceneId,StringComparison.Ordinal);
        double initialPrecipitation=_currentScene.IsDry?0:restored?Clamp01(_loaded.RainIntensity,_currentScene.Precipitation):_currentScene.Precipitation;
        _rain=new RainOverlay{RainIntensity=initialPrecipitation,SnowMode=_currentScene.Snow,
            TrafficIntensity=_currentScene.Traffic,WindshieldBottom=_currentScene.GlassBottom,WindshieldLeftBottom=_currentScene.GlassLeft,Wipers=restored&&!_currentScene.IsDry&&_loaded.Wipers,MotionEnabled=!_preview};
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
        _root.Children.Add(_playlistPanel); Content=_root;
    }

    private FrameworkElement BuildHeader()
    {
        var g=new Grid{Margin=new Thickness(22,16,22,0),VerticalAlignment=VerticalAlignment.Top};
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var brand=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var emblem=new Border{Width=43,Height=43,CornerRadius=new CornerRadius(12),Background=GoldDark,
            BorderBrush=Ink("#C28D57"),BorderThickness=new Thickness(1),Margin=new Thickness(0,0,10,0),
            Child=Txt("ND",15,Gold,FontWeights.Bold)};
        ((TextBlock)emblem.Child).HorizontalAlignment=HorizontalAlignment.Center;
        ((TextBlock)emblem.Child).VerticalAlignment=VerticalAlignment.Center;brand.Children.Add(emblem);
        var names=new StackPanel{VerticalAlignment=VerticalAlignment.Center};names.Children.Add(Txt("NIGHT DRIVE",19,TextInk,FontWeights.Bold));
        _sceneButton=Btn(_currentScene.Title+" ▾",()=>{if(_preview)return;_mixPopup.IsOpen=false;_scenePopup.IsOpen=true;},"Выбрать одну из трёх локаций");
        _sceneButton.MinHeight=25;_sceneButton.Padding=new Thickness(8,3,8,3);_sceneButton.FontSize=11;
        _sceneButton.HorizontalAlignment=HorizontalAlignment.Left;_sceneButton.Margin=new Thickness(0,3,0,0);
        _brandSub=_sceneButton;names.Children.Add(_brandSub);brand.Children.Add(names);g.Children.Add(brand);
        _scenePopup=BuildScenePopup();

        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        _mixButton=Btn("Погода / звук ▾",()=>{if(_preview)return;_scenePopup.IsOpen=false;_mixPopup.IsOpen=true;},"Осадки, дворники и независимый микшер окружения");
        _mixButton.Margin=new Thickness(0,0,5,0);actions.Children.Add(_mixButton);
        _mixPopup=BuildMixPopup();
        _ambienceButton=Btn("Звук окружения",()=>{if(_preview)return;ApplySoundMix();_ambience.Enabled=!_ambience.Enabled;RefreshTransport();},
            "Оригинальные атмосферные петли · независимо от громкости музыки");
        _ambienceButton.Margin=new Thickness(0,0,5,0);actions.Children.Add(_ambienceButton);
        var timeBox=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(7,0,9,0)};
        _time=Txt("",20,TextInk,FontWeights.SemiBold);_time.HorizontalAlignment=HorizontalAlignment.Right;timeBox.Children.Add(_time);
        var local=Txt("МЕСТНОЕ ВРЕМЯ",9,Dim,FontWeights.SemiBold);local.HorizontalAlignment=HorizontalAlignment.Right;timeBox.Children.Add(local);actions.Children.Add(timeBox);
        _compactButton=Btn("Компактно",()=>ApplyCompact(!_compact),"Переключить компактный режим");actions.Children.Add(_compactButton);
        var card=Card(actions,new Thickness(8,6,8,6));Grid.SetColumn(card,1);g.Children.Add(card);return g;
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
        return MakePopup(_sceneButton,content);
    }
    private Popup BuildMixPopup()
    {
        var content=new StackPanel{Width=270};
        content.Children.Add(Txt("ПОГОДА / ЗВУК",11,Gold,FontWeights.Bold));
        var weather=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,9,0,7)};
        _rainButton=Btn("Дождь",ToggleRain,"Включить или выключить осадки");weather.Children.Add(_rainButton);
        _wiperButton=Btn("Дворники",()=>{if(_currentScene.IsDry)return;_rain.Wipers=!_rain.Wipers;MarkDirty();RefreshTransport();},"Переключить дворники");
        _wiperButton.Margin=new Thickness(6,0,0,0);weather.Children.Add(_wiperButton);content.Children.Add(weather);
        _precipLabel=Txt("",12,Dim);content.Children.Add(_precipLabel);
        _rainAmount=SliderControl(0,1,_rain.RainIntensity,"Интенсивность осадков");
        _rainAmount.Margin=new Thickness(1,2,1,7);
        _rainAmount.ValueChanged+=(_,e)=>{if(_syncing||_currentScene.IsDry)return;_rain.RainIntensity=e.NewValue;if(e.NewValue>.01)_lastRain=e.NewValue;ApplySoundMix();MarkDirty();RefreshTransport();};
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
        Child=Card(child,new Thickness(13),11)
    };

    private FrameworkElement BuildDock()
    {
        var outer=new StackPanel{VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Stretch,
            MaxWidth=1120,Margin=new Thickness(22,0,22,20)};
        var content=new StackPanel();var upper=new Grid();
        upper.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        upper.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var track=new Grid();track.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var icon=new Border{Width=51,Height=51,Background=Gradient("#493626","#2B2930",135),CornerRadius=new CornerRadius(10),
            BorderBrush=Ink("#8F6B4C"),BorderThickness=new Thickness(1),Margin=new Thickness(0,0,12,0),Child=Txt("◎",31,Gold)};
        ((TextBlock)icon.Child).HorizontalAlignment=HorizontalAlignment.Center;((TextBlock)icon.Child).VerticalAlignment=VerticalAlignment.Center;track.Children.Add(icon);
        var details=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        _current=Txt("",20,TextInk,FontWeights.SemiBold);_current.TextTrimming=TextTrimming.CharacterEllipsis;details.Children.Add(_current);
        _source=Txt("",11,Dim);_source.TextTrimming=TextTrimming.CharacterEllipsis;_source.Margin=new Thickness(0,3,0,0);details.Children.Add(_source);
        Grid.SetColumn(details,1);track.Children.Add(details);upper.Children.Add(track);
        var commands=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
        _star=Btn("☆",ToggleFavorite,"Добавить или убрать текущую запись из избранного");_star.MinWidth=38;_star.FontSize=20;_star.Padding=new Thickness(7,4,7,4);commands.Children.Add(_star);
        var files=Btn("+ Файлы",AddFilesDialog,"Выбрать локальные аудиофайлы");files.Margin=new Thickness(5,0,0,0);commands.Children.Add(files);
        var station=Btn("+ Станция",AddStationDialog,"Добавить прямую ссылку на интернет-радио");station.Margin=new Thickness(5,0,0,0);commands.Children.Add(station);
        _showPlaylist=Btn("Список",TogglePlaylist,"Открыть плейлист");_showPlaylist.Margin=new Thickness(5,0,0,0);commands.Children.Add(_showPlaylist);
        Grid.SetColumn(commands,1);upper.Children.Add(commands);content.Children.Add(upper);
        content.Children.Add(new Border{Height=1,Background=Edge,Opacity=.7,Margin=new Thickness(0,11,0,11)});

        var controls=new Grid();controls.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});controls.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});controls.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var transport=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        _previous=Btn("‹",()=>_audio.Previous(),"Предыдущая запись");_previous.MinWidth=37;_previous.Height=40;_previous.FontSize=25;_previous.Padding=new Thickness(3);transport.Children.Add(_previous);
        _play=Btn("▶",()=>_audio.Toggle(),"Воспроизведение / пауза · Пробел");_play.MinWidth=53;_play.Height=46;_play.FontSize=19;_play.Padding=new Thickness(8,4,8,4);_play.Background=Gold;_play.Foreground=Ink("#1A1A19");_play.BorderBrush=Gold;_play.Margin=new Thickness(7,0,7,0);transport.Children.Add(_play);
        _next=Btn("›",()=>_audio.Next(),"Следующая запись");_next.MinWidth=37;_next.Height=40;_next.FontSize=25;_next.Padding=new Thickness(3);transport.Children.Add(_next);controls.Children.Add(transport);
        var progress=new Grid{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(15,0,15,0)};
        progress.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});progress.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var timeline=new Grid();timeline.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(39)});timeline.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});timeline.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(39)});
        _elapsed=Txt("0:00",11,Dim);_elapsed.VerticalAlignment=VerticalAlignment.Center;timeline.Children.Add(_elapsed);
        _seek=SliderControl(0,1,0,"Позиция в записи");_seek.Margin=new Thickness(4,0,4,0);
        _seek.ValueChanged+=(_,e)=>{if(!_syncing&&!_seek.IsMouseCaptureWithin)_audio.Seek(e.NewValue);};
        _seek.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler((_,_)=>{if(!_syncing)_audio.Seek(_seek.Value);}));
        _seek.PreviewMouseLeftButtonUp+=(_,_)=>{if(!_syncing)_audio.Seek(_seek.Value);};
        Grid.SetColumn(_seek,1);timeline.Children.Add(_seek);_duration=Txt("—",11,Dim);_duration.TextAlignment=TextAlignment.Right;_duration.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(_duration,2);timeline.Children.Add(_duration);progress.Children.Add(timeline);
        _status=Txt("",11,Gold);_status.TextTrimming=TextTrimming.CharacterEllipsis;_status.HorizontalAlignment=HorizontalAlignment.Center;_status.Margin=new Thickness(1,2,1,0);Grid.SetRow(_status,1);progress.Children.Add(_status);Grid.SetColumn(progress,1);controls.Children.Add(progress);
        var sound=new StackPanel{VerticalAlignment=VerticalAlignment.Center};var volumeLine=new StackPanel{Orientation=Orientation.Horizontal};volumeLine.Children.Add(Txt("Громкость",11,Dim));_volumeText=Txt("",11,Gold,FontWeights.SemiBold);_volumeText.Margin=new Thickness(8,0,0,0);volumeLine.Children.Add(_volumeText);sound.Children.Add(volumeLine);
        _volume=SliderControl(0,1,_audio.Volume,"Громкость");_volume.Width=118;_volume.Margin=new Thickness(0,4,0,0);_volume.ValueChanged+=(_,e)=>{if(_syncing)return;_audio.Volume=e.NewValue;MarkDirty();};sound.Children.Add(_volume);Grid.SetColumn(sound,2);controls.Children.Add(sound);content.Children.Add(controls);
        outer.Children.Add(Card(content,new Thickness(17,15,17,14),14));
        _notice=Txt("",11,Dim);_notice.HorizontalAlignment=HorizontalAlignment.Right;_notice.Margin=new Thickness(4,5,4,0);_notice.Visibility=Visibility.Collapsed;outer.Children.Add(_notice);return outer;
    }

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
        var heading=new StackPanel();heading.Children.Add(Txt("ПЛЕЙЛИСТ",11,Gold,FontWeights.Bold));
        _playlistCount=Txt("",12,Dim);_playlistCount.Margin=new Thickness(0,4,0,0);heading.Children.Add(_playlistCount);head.Children.Add(heading);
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

        var card=Card(body,new Thickness(13),13);card.Width=328;card.Height=430;
        card.VerticalAlignment=VerticalAlignment.Bottom;card.HorizontalAlignment=HorizontalAlignment.Right;
        card.Margin=new Thickness(0,0,23,194);card.Visibility=Visibility.Collapsed;
        _root.SizeChanged+=(_,e)=>{card.Height=Math.Clamp(e.NewSize.Height-222,218,430);};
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
            _current.Text=item is null?"Твоя музыка":DisplayTitle(item);
            _source.Text=item is null?"Локальные записи / свои станции":item.IsStream?"ИНТЕРНЕТ-РАДИО · твоя станция":_previewPlaylist?"СОБСТВЕННЫЙ ТЕСТОВЫЙ ФОН":"ЛОКАЛЬНАЯ ЗАПИСЬ";
            _status.Text=_audio.Status;_status.Foreground=_audio.IsPlaying?Gold:Dim;
            _play.Content=_audio.IsPlaying?"Ⅱ":"▶";_play.IsEnabled=_previous.IsEnabled=_next.IsEnabled=_audio.Tracks.Count>0;
            _star.IsEnabled=item is not null;bool favorite=item is not null&&IsFavorite(item);_star.Content=favorite?"★":"☆";Active(_star,favorite);
            var duration=_audio.Duration;var position=_audio.Position;bool canSeek=item?.IsStream==false&&duration>TimeSpan.Zero;
            _seek.IsEnabled=canSeek;if(!_seek.IsMouseCaptureWithin)_seek.Value=canSeek?Math.Clamp(position.TotalSeconds/duration.TotalSeconds,0,1):0;
            _elapsed.Text=item?.IsStream==true?(_audio.IsPlaying&&_audio.Status=="Станция в эфире"?"LIVE":"—"):ClockText(position);_duration.Text=canSeek?ClockText(duration):"—";
            if(!_volume.IsMouseCaptureWithin)_volume.Value=_audio.Volume;_volumeText.Text=$"{_audio.Volume*100:0}%";
            RefreshAtmosphere();
            Active(_ambienceButton,_ambience.Enabled);_ambienceButton.Content=_ambience.Enabled?"Звук вкл.":"Звук окружения";
            Active(_showPlaylist,_playlistOpen);_compactButton.Content=_compact?"Развернуть":"Компактно";RefreshTracks();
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
                var code=Txt($"{i+1:00}",10,Dim,FontWeights.SemiBold);code.Margin=new Thickness(0,0,9,0);code.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(code);
                var detail=new StackPanel();var title=Txt(titleText,13,TextInk,FontWeights.SemiBold);title.TextTrimming=TextTrimming.CharacterEllipsis;detail.Children.Add(title);
                var state=Txt(t.IsStream?"СТАНЦИЯ":"ФАЙЛ",9,Dim,FontWeights.SemiBold);state.TextTrimming=TextTrimming.CharacterEllipsis;detail.Children.Add(state);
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
        if(_compact)ApplyCompact(false);_playlistOpen=!_playlistOpen;RefreshPlaylistVisibility();
    }
    private void RefreshPlaylistVisibility()
    {
        _playlistPanel.Visibility=_playlistOpen&&!_compact?Visibility.Visible:Visibility.Collapsed;Active(_showPlaylist,_playlistOpen&&!_compact);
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
        if(chosen.Id==_currentScene.Id&&_sceneImage.Source!=null){_scenePopup.IsOpen=false;return;}
        var art=LoadCockpit(chosen);
        if(art is null){SetNotice("Локация пока недоступна · изображение не найдено");_scenePopup.IsOpen=false;return;}
        _sceneImage.Source=art;_currentScene=chosen;
        _rain.SnowMode=chosen.Snow;_rain.TrafficIntensity=chosen.Traffic;_rain.WindshieldBottom=chosen.GlassBottom;_rain.WindshieldLeftBottom=chosen.GlassLeft;
        _rain.RainIntensity=chosen.Precipitation;_rain.Wipers=false;
        _lastRain=Math.Max(.15,chosen.Precipitation);
        ApplySoundMix();_scenePopup.IsOpen=false;
        MarkDirty();SetNotice($"Локация: {chosen.Title}");RefreshTransport();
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
        if(_currentScene.IsDry)return;
        if(_rain.RainIntensity>.01){_lastRain=_rain.RainIntensity;_rain.RainIntensity=0;}
        else _rain.RainIntensity=Math.Clamp(_lastRain,.15,1);
        ApplySoundMix();MarkDirty();RefreshTransport();
    }
    private void RefreshAtmosphere()
    {
        bool enabled=!_currentScene.IsDry;
        _sceneButton.Content=_currentScene.Title+" ▾";
        foreach(var option in _sceneOptions)Active(option.Value,option.Key==_currentScene.Id);
        if(!_rainAmount.IsMouseCaptureWithin)_rainAmount.Value=_rain.RainIntensity;
        _rainButton.IsEnabled=enabled;_wiperButton.IsEnabled=enabled;_rainAmount.IsEnabled=enabled;
        _rainButton.Content=_currentScene.IsDry?"Сухо":_rain.RainIntensity>.01?(_currentScene.Snow?"Снег":"Дождь"):"Без осадков";
        _precipLabel.Text=_currentScene.IsDry?"Сухой проспект · без осадков":$"Интенсивность · {_rain.RainIntensity*100:0}%";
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
        if(_preview)compact=false;if(!initial&&_compact==compact)return;
        if(compact)
        {
            if(!initial){_restoreMax=WindowState==WindowState.Maximized;var restored=RestoreBounds;_fullWidth=restored.Width>800?restored.Width:Math.Max(800,Width);_fullHeight=restored.Height>480?restored.Height:Math.Max(480,Height);WindowState=WindowState.Normal;}
            MinWidth=690;MinHeight=245;Width=790;Height=270;_playlistOpen=false;
        }
        else if(!initial){MinWidth=800;MinHeight=480;Width=Math.Max(MinWidth,_fullWidth);Height=Math.Max(MinHeight,_fullHeight);if(_restoreMax)WindowState=WindowState.Maximized;}
        _compact=compact;_scene.Visibility=compact?Visibility.Collapsed:Visibility.Visible;_rain.MotionEnabled=!compact&&!_preview;
        _brandSub.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        _scenePopup.IsOpen=false;_mixPopup.IsOpen=false;
        _root.Background=compact?Gradient("#172732","#0A131B",135):Back;
        RefreshPlaylistVisibility();if(!initial)MarkDirty();RefreshTransport();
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
                QueueOrder=_audio.Tracks.Select(t=>t.Source).ToList(),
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
    private static Border Card(UIElement child,Thickness padding,double radius=11)=>new(){Background=PanelBrush,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(radius),Padding=padding,Child=child};
    private static void Active(Button button,bool active){button.Background=active?GoldDark:Soft;button.Foreground=active?Gold:TextInk;}

    private static Style MakeButtonStyle()=>(Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Button}">
          <Setter Property="Background" Value="#E423333D"/><Setter Property="Foreground" Value="#FFF0EFEA"/>
          <Setter Property="BorderBrush" Value="#FF3D4D54"/><Setter Property="BorderThickness" Value="1"/>
          <Setter Property="Padding" Value="10,6"/><Setter Property="MinHeight" Value="32"/>
          <Setter Property="FontSize" Value="12"/><Setter Property="FontWeight" Value="SemiBold"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="{x:Type Button}">
              <Border x:Name="Frame" Background="{TemplateBinding Background}"
                BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"
                CornerRadius="8" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Frame" Property="BorderBrush" Value="#FFF5BA7A"/></Trigger>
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
                <Border Height="3" Background="#FF43545E" CornerRadius="2" VerticalAlignment="Center"/>
                <Track x:Name="PART_Track" IsDirectionReversed="{TemplateBinding IsDirectionReversed}" Minimum="{TemplateBinding Minimum}"
                  Maximum="{TemplateBinding Maximum}" Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
                  <Track.DecreaseRepeatButton>
                    <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                      <RepeatButton.Template><ControlTemplate TargetType="{x:Type RepeatButton}"><Grid Background="Transparent">
                        <Border Background="#FFDCA66A" Height="3" CornerRadius="2" VerticalAlignment="Center"/>
                      </Grid></ControlTemplate></RepeatButton.Template>
                    </RepeatButton>
                  </Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Width="11" Height="11" VerticalAlignment="Center">
                    <Thumb.Template><ControlTemplate TargetType="{x:Type Thumb}"><Ellipse Fill="#FFF5BA7A" Stroke="#FFF3DED0" StrokeThickness=".8"/></ControlTemplate></Thumb.Template>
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
          <Setter Property="Foreground" Value="#FFF0EFEA"/><Setter Property="Padding" Value="8,7"/>
          <Setter Property="Margin" Value="0,1"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/>
          <Setter Property="Template"><Setter.Value>
            <ControlTemplate TargetType="{x:Type ListBoxItem}">
              <Border x:Name="Row" Background="#00101B24" BorderBrush="Transparent" BorderThickness="1" CornerRadius="7" Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Row" Property="Background" Value="#E425333C"/></Trigger>
                <Trigger Property="IsSelected" Value="True"><Setter TargetName="Row" Property="Background" Value="#FF493829"/><Setter TargetName="Row" Property="BorderBrush" Value="#FF8E6A49"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Setter.Value></Setter>
        </Style>
        """);

    private static Brush Ink(string value){var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)!);b.Freeze();return b;}
    private static Brush Gradient(string a,string b,double angle)=>new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a)!,(Color)ColorConverter.ConvertFromString(b)!,angle);
}






