using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NightDriveRadio;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && string.Equals(args[0], "--probe", StringComparison.OrdinalIgnoreCase))
            return RadioProbe.Run(args[1]);
        if (args.Length == 2 && string.Equals(args[0], "--video-probe", StringComparison.OrdinalIgnoreCase))
            return VideoProbe.Run(args[1]);
        if (args.Length == 2 && string.Equals(args[0], "--queue-probe", StringComparison.OrdinalIgnoreCase))
            return QueueProbe.Run(args[1]);
        if (args.Length != 0)
        {
            string destination;
            string? sceneId = null;
            bool previewPlaylist = false;
            bool previewCompact = false;
            bool previewEqualizer = false;
            bool previewSleep = false;
            if (args.Length == 2 && string.Equals(
                    args[0], "--render", StringComparison.OrdinalIgnoreCase))
            {
                destination = args[1];
            }
            else if (args.Length == 2 && string.Equals(args[0], "--render-compact", StringComparison.OrdinalIgnoreCase))
            {
                destination = args[1];
                previewCompact = true;
            }
            else if (args.Length == 2 && string.Equals(args[0], "--render-playlist", StringComparison.OrdinalIgnoreCase))
            {
                destination = args[1];
                sceneId = "dry-ring";
                previewPlaylist = true;
            }
            else if (args.Length == 2 && string.Equals(args[0], "--render-equalizer", StringComparison.OrdinalIgnoreCase))
            {
                destination = args[1]; previewEqualizer = true;
            }
            else if (args.Length == 2 && string.Equals(args[0], "--render-sleep", StringComparison.OrdinalIgnoreCase))
            { destination = args[1]; previewSleep = true; }
            else if (args.Length == 3 && string.Equals(
                         args[0], "--render-scene", StringComparison.OrdinalIgnoreCase)
                     && args[1] is ("rain-city" or "dry-ring" or "snow-quarter"))
            {
                sceneId = args[1];
                destination = args[2];
            }
            else return 2;

            try
            {
                return RenderPreview(destination, sceneId, previewPlaylist, previewCompact, previewEqualizer, previewSleep);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        // Ordinary interactive startup. MainWindow owns explicit Play actions;
        // merely opening the app does not open a file or connect to a stream.
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var window = new MainWindow();
        app.MainWindow = window;
        return app.Run(window);
    }

    private static int RenderPreview(string destination, string? sceneId = null, bool previewPlaylist = false, bool previewCompact = false, bool previewEqualizer = false, bool previewSleep = false)
    {
        int width = previewCompact ? 790 : 1600;
        int height = previewCompact ? 270 : 900;

        // A real content render from the same UI, not a reconstruction.
        // Preview mode must remain silent, inert and avoid loading/saving
        // user settings. Its window is never shown or activated.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new MainWindow(preview: true, previewScene: sceneId, previewPlaylist: previewPlaylist, previewCompact: previewCompact, previewEqualizer: previewEqualizer, previewSleep: previewSleep);
        app.MainWindow = window;

        if (window.Content is not FrameworkElement content)
            throw new InvalidOperationException("MainWindow.Content is not a renderable FrameworkElement.");

        var size = new Size(width, height);
        content.Width = width;
        content.Height = height;
        content.Measure(size);
        content.Arrange(new Rect(new Point(0, 0), size));
        content.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        bitmap.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string path = Path.GetFullPath(destination);
        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder))
            Directory.CreateDirectory(folder);

        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            encoder.Save(stream);

        // No dispatcher message loop, focus change, media or visible startup.
        // Process exit disposes preview resources; normal application settings
        // remain owned by the interactive path.
        return 0;
    }
}
