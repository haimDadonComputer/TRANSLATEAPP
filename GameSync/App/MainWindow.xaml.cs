using System.Text.Json;
using System.Windows.Input;
using Microsoft.Win32;
using System.ComponentModel;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace GameSync;

public partial class MainWindow : Window
{
    readonly Lexicon db;
    readonly Session session;
    readonly ControlModel vm;
    readonly string settings;
    Options saved;
    bool ready, closing;
    Display? Monitor => Screens.SelectedItem as Display;
    readonly List<Area> areas = [];
    RectI[] Boxes => Monitor is not Display d ? [] : Full.IsChecked == true ? [d.Bounds] : areas.Select(a => a.Pixels(d.Bounds)).ToArray();
    [STAThread]
    static void Main()
    {
        var app = new Application();
        app.DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show("לא ניתן להשלים את הפעולה. " + e.Exception.Message, "GameSync");
            e.Handled = true;
        };
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSync.Fresh", "v1");
        Directory.CreateDirectory(path);
        app.Run(new MainWindow(path));
    }
    internal MainWindow(string path)
    {
        InitializeComponent();
        Example.SizeChanged += SampleChanged;
        db = new(Path.Combine(path, "lexicon.sqlite"));
        settings = Path.Combine(path, "preferences.json");
        Preferences prefs = new();
        try { if (File.Exists(settings)) prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings)) ?? new(); }
        catch (JsonException) { }
        DataContext = vm = new ControlModel(ToggleRun);
        session = new Session(Dispatcher, db, (phase, message) => UpdateStatus(message));
        saved = prefs.Style ?? new();
        session.Configure(saved);
        LoadOptions(saved);
        var devices = Display.All();
        Screens.ItemsSource = devices;
        Screens.SelectedItem = devices.FirstOrDefault(d => d.Id == prefs.Monitor);
        if (Monitor != null) areas.AddRange(prefs.Areas ?? []);
        if (prefs.Regional) Regions.IsChecked = true;
        BindAreas();
        ready = true;
        Loaded += (_, _) =>
        {
            UpdateStatus(); ExamplePaint();
            if (Monitor != null) PreviewHint.Text = "לחצו על רענון תצוגה כדי לצפות בצג שנשמר";
        };
        LocationChanged += (_, _) => CheckOverlap();
        SizeChanged += (_, _) => CheckOverlap();
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        Closing += CloseWindow;
    }
    void Persist()
    {
        File.WriteAllText(settings + ".tmp", JsonSerializer.Serialize(new Preferences(Monitor?.Id, Regions.IsChecked == true, areas.ToArray(), saved)));
        File.Move(settings + ".tmp", settings, true);
    }
    async void CloseWindow(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        e.Cancel = true;
        IsEnabled = false;
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        await session.Stop();
        try { Persist(); } catch (IOException) { MessageBox.Show("לא ניתן לשמור הגדרות."); }
        db.Dispose();
        closing = true;
        _ = Dispatcher.BeginInvoke(Close);
    }
    void DisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(async () =>
    {
        if (closing) return;
        await session.Stop();
        Screens.ItemsSource = Display.All();
        Screens.SelectedIndex = -1;
        areas.Clear(); BindAreas();
        PreviewImage.Source = null;
        PreviewHint.Text = "מיפוי הצגים השתנה. בחרו צג מחדש";
        UpdateStatus(PreviewHint.Text);
    });
    bool Overlap() => IsLoaded && WindowState != WindowState.Minimized && Boxes.Any(b => b.IntersectsWith(Desktop.Bounds(this)));
    async void CheckOverlap()
    {
        if (!ready || closing) return;
        if (!vm.Editable && Overlap()) await session.Stop();
        UpdateStatus();
    }
    void UpdateStatus(string message = "")
    {
        var problem = Monitor == null ? "יש לבחור צג ללכידה" : Boxes.Length == 0 ? "יש לסמן אזור בתצוגה המקדימה" :
            Boxes.Any(b => b.Width < 20 || b.Height < 12) ? "אזור קטן מדי. הגדילו את המלבן" :
            Overlap() ? "חלון השליטה מכסה את הלכידה. העבירו אותו לצג השני." : null;
        vm.Update(session.Phase, Monitor, Regions.IsChecked == true, areas.Count, problem, message);
    }
    async void ToggleRun()
    {
        Keyboard.Focus(Neutral);
        if (!vm.Editable) { await session.Stop(); return; }
        UpdateStatus();
        if (vm.Problem != null || Monitor == null) return;
        if (!Display.All().Contains(Monitor)) { DisplayChanged(null, EventArgs.Empty); return; }
        Persist();
        session.Start(Monitor, Boxes);
        Keyboard.Focus(Neutral);
    }
    void SelectDisplay(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        areas.Clear(); BindAreas();
        RefreshPreview(this, new()); UpdateStatus(); Persist();
    }
    void RefreshPreview(object sender, RoutedEventArgs e)
    {
        PreviewImage.Source = null;
        if (Monitor is not Display d) return;
        try { PreviewImage.Source = Desktop.Preview(d.Bounds); PreviewHint.Text = ""; DrawAreas(); }
        catch { PreviewHint.Text = "לא ניתן ללכוד את הצג. נסו מצב חלון ללא מסגרת."; }
    }
    async void Identify(object sender, RoutedEventArgs e)
    {
        Toggle.IsEnabled = false;
        var overlays = new List<Overlay>();
        try
        {
            foreach (var d in Display.All())
            {
                var o = new Overlay(d.Bounds);
                overlays.Add(o);
                o.Open();
                o.Paint([new Caption(d.Number.ToString(), new RectI(d.Bounds.Left, d.Bounds.Top + d.Bounds.Height * 3 / 5, d.Bounds.Width, 1))], new Options(Size: 14, Background: .9));
            }
            await Task.Delay(1600);
        }
        finally { foreach (var o in overlays) o.Close(); Toggle.ClearValue(IsEnabledProperty); }
    }
    void ScopeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        DrawAreas(); UpdateStatus();
    }
    void SurfaceSize(object sender, SizeChangedEventArgs e) => DrawAreas();
    Rect Picture()
    {
        if (Monitor == null) return Rect.Empty;
        var b = Monitor.Bounds;
        var scale = Math.Min(Surface.ActualWidth / b.Width, Surface.ActualHeight / b.Height);
        var w = b.Width * scale; var h = b.Height * scale;
        return new((Surface.ActualWidth - w) / 2, (Surface.ActualHeight - h) / 2, w, h);
    }
    static Rect Map(Area a, Rect p) => new(p.X + p.Width * a.X, p.Y + p.Height * a.Y, p.Width * a.Width, p.Height * a.Height);
    void DrawAreas()
    {
        Surface.Children.Clear();
        var pic = Picture();
        if (Full.IsChecked == true || pic.IsEmpty || PreviewImage.Source == null) return;
        for (int i = 0; i < areas.Count; i++)
        {
            var r = Map(areas[i], pic);
            var shape = new Rectangle
            {
                Width = r.Width,
                Height = r.Height,
                StrokeThickness = 2,
                Fill = new SolidColorBrush(Color.FromArgb(46, 40, 110, 255)),
                Stroke = i == Areas.SelectedIndex ? Brushes.White : Brushes.DeepSkyBlue
            };
            Place(shape, r.X, r.Y);
            Place(new TextBlock { Text = areas[i].Name, Background = Brushes.RoyalBlue, Foreground = Brushes.White, Padding = new Thickness(4, 1, 4, 1) }, r.X, Math.Max(0, r.Y - 23));
            foreach (var x in new[] { r.Left, r.Right }) foreach (var y in new[] { r.Top, r.Bottom })
                Place(new Rectangle { Width = 8, Height = 8, Fill = Brushes.White }, x - 4, y - 4);
        }
        void Place(UIElement v, double x, double y) { Canvas.SetLeft(v, x); Canvas.SetTop(v, y); Surface.Children.Add(v); }
    }
    Point anchor;
    Area? moving;
    int index = -1;
    Area? original;
    void Press(object sender, MouseButtonEventArgs e)
    {
        var p = Picture();
        var at = e.GetPosition(Surface);
        if (!p.Contains(at) || p.Width == 0 || Full.IsChecked == true || PreviewImage.Source == null) return;
        anchor = at; moving = null;
        index = areas.FindLastIndex(a => { var r = Map(a, p); r.Inflate(5, 5); return r.Contains(at); });
        original = index >= 0 ? areas[index] : null;
        if (original != null)
        {
            var r = Map(original, p);
            if (Math.Min(Math.Abs(at.X - r.Left), Math.Abs(at.X - r.Right)) < 9 &&
                Math.Min(Math.Abs(at.Y - r.Top), Math.Abs(at.Y - r.Bottom)) < 9)
                anchor = new(at.X < r.Left + r.Width / 2 ? r.Right : r.Left, at.Y < r.Top + r.Height / 2 ? r.Bottom : r.Top);
            else moving = original;
        }
        else
        {
            index = areas.Count;
            areas.Add(new($"אזור {index + 1}", 0, 0, 0, 0));
        }
        Surface.CaptureMouse(); BindAreas(index);
    }
    void Drag(object sender, MouseEventArgs e)
    {
        if (!Surface.IsMouseCaptured || index < 0 || index >= areas.Count) return;
        var p = Picture(); var at = e.GetPosition(Surface);
        double x = Math.Clamp(at.X, p.X, p.Right), y = Math.Clamp(at.Y, p.Y, p.Bottom);
        if (moving is Area a) areas[index] = a with { X = Math.Clamp(a.X + (x - anchor.X) / p.Width, 0, 1 - a.Width), Y = Math.Clamp(a.Y + (y - anchor.Y) / p.Height, 0, 1 - a.Height) };
        else areas[index] = new(areas[index].Name, (Math.Min(anchor.X, x) - p.X) / p.Width, (Math.Min(anchor.Y, y) - p.Y) / p.Height,
            Math.Abs(x - anchor.X) / p.Width, Math.Abs(y - anchor.Y) / p.Height);
        DrawAreas();
    }
    void Release(object sender, MouseButtonEventArgs e)
    {
        if (!Surface.IsMouseCaptured) return;
        Surface.ReleaseMouseCapture();
        if (index >= 0 && index < areas.Count && (areas[index].Width < .01 || areas[index].Height < .01))
        {
            if (original == null) areas.RemoveAt(index); else areas[index] = original;
        }
        BindAreas(index); index = -1;
    }
    void BindAreas(int selected = 0)
    {
        Areas.ItemsSource = areas.ToArray(); Areas.SelectedIndex = Math.Min(selected, areas.Count - 1);
        DrawAreas();
        if (ready) UpdateStatus();
    }
    void AreaChanged(object sender, SelectionChangedEventArgs e) { if (ready) DrawAreas(); }
    void AddStrip(object sender, RoutedEventArgs e)
    {
        if (Monitor == null) return;
        Regions.IsChecked = true;
        if (!areas.Contains(Area.Strip)) areas.Add(Area.Strip);
        BindAreas(areas.Count - 1);
    }
    void ClearAreas(object sender, RoutedEventArgs e) { areas.Clear(); BindAreas(); }
    void RemoveArea(object sender, RoutedEventArgs e) { if (Areas.SelectedIndex >= 0) areas.RemoveAt(Areas.SelectedIndex); BindAreas(); }
    void Rename(object sender, RoutedEventArgs e)
    {
        int i = Areas.SelectedIndex; if (i < 0) return;
        var input = new TextBox { Text = areas[i].Name, MaxLength = 48 };
        if (Ask("שם האזור", input) && input.Text.Trim() != "") { areas[i] = areas[i] with { Name = input.Text.Trim() }; BindAreas(i); }
    }
    Options Form() => new(FontScale.Value, (string)((ComboBoxItem)Colors.SelectedItem).Tag, Outline.IsChecked == true,
        OpacityScale.Value, Position.SelectedIndex, Collect.IsChecked == true, Partial.IsChecked == true, Speed.SelectedIndex);
    void LoadOptions(Options o)
    {
        FontScale.Value = o.Size;
        Colors.SelectedIndex = o.Color == "#FFFFFF" ? 0 : o.Color == "#FFE173" ? 1 : 2;
        Outline.IsChecked = o.Outline; OpacityScale.Value = o.Background; Position.SelectedIndex = o.Position;
        Collect.IsChecked = o.Collect; Partial.IsChecked = o.Partial; Speed.SelectedIndex = o.Speed;
        ExamplePaint();
    }
    void SampleChanged(object sender, RoutedEventArgs e) { if (ready) ExamplePaint(); }
    void ExamplePaint()
    {
        var dpi = VisualTreeHelper.GetDpi(Example);
        Example.StyleOptions = Form() with { Size = FontScale.Value * 5 };
        Example.Frames = [new Caption("לחצו על E כדי להמשיך", new RectI(0, (int)(52 * dpi.DpiScaleY), (int)(Example.ActualWidth * dpi.DpiScaleX), 18))];
        Example.InvalidateVisual();
    }
    void SaveStyle(object sender, RoutedEventArgs e) { saved = Form(); session.Configure(saved); Persist(); UpdateStatus("ההגדרות נשמרו"); }
    void Defaults(object sender, RoutedEventArgs e) => LoadOptions(new());
    void CancelStyle(object sender, RoutedEventArgs e) => LoadOptions(saved);
}
