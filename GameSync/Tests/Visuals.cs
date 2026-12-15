using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using GameSync;
using GameSync.Core;

internal static partial class Program
{
    static void Snapshot(System.Windows.FrameworkElement element, string file)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(file);
        encoder.Save(output);
    }
    static async Task Visuals()
    {
        var path = Directory.CreateTempSubdirectory("GameSync-ui-").FullName;
        using (var db = new Lexicon(Path.Combine(path, "lexicon.sqlite")))
        {
            db.Save(First, He1);
            db.Save(Second, He2);
        }
        var window = new MainWindow(path) { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        for (int i = 0; i < 3; i++)
        {
            window.Tabs.SelectedIndex = i;
            await Render();
            Snapshot((System.Windows.FrameworkElement)window.Content, $"tab{i}.png");
        }
        window.Close();
        await Render();
    }
}
