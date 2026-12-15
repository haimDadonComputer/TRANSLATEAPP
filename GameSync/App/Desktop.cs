using System.Drawing.Imaging;
using System.ComponentModel;
using System.Windows.Media.Imaging;
using Screen = System.Windows.Forms.Screen;
using Bitmap = System.Drawing.Bitmap;

namespace GameSync;

internal record Display(int Number, string Id, RectI Bounds, string Label)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Device
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string name, int i, ref Device device, int flags);
    public static Display[] All() => Screen.AllScreens.OrderBy(s => s.DeviceName).Select((s, i) =>
    {
        Device d = new() { Size = Marshal.SizeOf<Device>() };
        EnumDisplayDevices(s.DeviceName, 0, ref d, 1);
        var r = s.Bounds;
        return new Display(i + 1, $"{s.DeviceName}|{d.Id}|{r}", r,
            $"{i + 1}  ·  {d.Description ?? s.DeviceName}   {r.Width} × {r.Height}  {(s.Primary ? "ראשי" : "")}");
    }).ToArray();
    public override string ToString() => Label;
}

internal static class Desktop
{
    public static Bitmap Read(RectI box)
    {
        var b = new Bitmap(box.Width, box.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            using var g = System.Drawing.Graphics.FromImage(b);
            g.CopyFromScreen(box.Location, System.Drawing.Point.Empty, box.Size, System.Drawing.CopyPixelOperation.SourceCopy);
            return b;
        }
        catch { b.Dispose(); throw; }
    }
    public static BitmapSource Preview(RectI r)
    {
        using var b = Read(r);
        var data = b.LockBits(new RectI(default, b.Size), ImageLockMode.ReadOnly, b.PixelFormat);
        try
        {
            var img = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * b.Height, data.Stride);
            img.Freeze();
            return img;
        }
        finally { b.UnlockBits(data); }
    }
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    struct NativeRect { public int Left, Top, Right, Bottom; }
    public static RectI Bounds(Window w)
    {
        GetWindowRect(new WindowInteropHelper(w).Handle, out var r);
        return RectI.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }
}

internal sealed class Overlay : Window
{
    [DllImport("user32", SetLastError = true)] static extern bool SetWindowDisplayAffinity(nint h, int flags);
    [DllImport("user32")] static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32", SetLastError = true)] static extern int SetWindowLongW(nint h, int index, int value);
    [DllImport("user32", SetLastError = true)] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, int flags);
    readonly RectI screen;
    readonly Ink ink = new();
    public Overlay(RectI bounds)
    {
        screen = bounds;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Focusable = false;
        IsHitTestVisible = false;
        ShowActivated = false;
        Topmost = true;
        Width = Height = 1;
        Content = ink;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            const int layered = 0x80000, transparent = 0x20, tool = 0x80, noActivate = 0x8000000;
            const int mask = layered | transparent | tool | noActivate;
            SetWindowLongW(h, -20, GetWindowLongW(h, -20) | mask);
            if ((GetWindowLongW(h, -20) & mask) != mask || !SetWindowDisplayAffinity(h, 0x11))
                throw new InvalidOperationException("לא ניתן להחריג את שכבת התרגום מהלכידה במצב התצוגה הנוכחי.");
        };
    }
    public void Open()
    {
        Show();
        var h = new WindowInteropHelper(this).Handle;
        if (!SetWindowPos(h, -1, screen.X, screen.Y, screen.Width, screen.Height, 0x10))
            throw new Win32Exception();
    }
    public void Paint(Caption[] frames, Options options)
    {
        ink.Frames = frames;
        ink.Offset = screen;
        ink.StyleOptions = options;
        ink.InvalidateVisual();
    }
}

internal sealed class Ink : FrameworkElement
{
    public Caption[] Frames = [];
    public RectI Offset;
    public Options StyleOptions = new();
    protected override void OnRender(DrawingContext dc)
    {
        var o = StyleOptions;
        var scale = VisualTreeHelper.GetDpi(this);
        var used = new List<Rect>();
        var w = ActualWidth; var h = ActualHeight;
        if (w < 60 || h < 40) return;
        foreach (var c in Frames)
        {
            var src = c.Box;
            double center = (src.X - Offset.X + src.Width / 2d) / scale.DpiScaleX;
            double y = (src.Y - Offset.Y) / scale.DpiScaleY;
            double below = y + src.Height / scale.DpiScaleY;
            double font = Math.Max(12, h * o.Size / 100);
            var txt = new FormattedText(c.Text, System.Globalization.CultureInfo.GetCultureInfo("he-IL"),
                FlowDirection.RightToLeft, new Typeface("Segoe UI Semibold"), font, Brushes.White, scale.PixelsPerDip)
            { MaxTextWidth = w - 40, TextAlignment = TextAlignment.Center };
            while (txt.Height > h - 26 && font > 9) txt.SetFontSize(--font);
            double width = Math.Min(w - 8, txt.Width + 28), height = txt.Height + 12;
            double left = Math.Clamp((o.Position == 2 ? w / 2 : center) - width / 2, 4, w - width - 4);
            double top = o.Position switch { 2 => h - height - 24, 1 => below + 6, _ => y >= height + 10 ? y - height - 6 : below + 6 };
            var rect = new Rect(left, Math.Clamp(top, 4, Math.Max(4, h - height - 4)), width, height);
            if (used.Any(r => r.IntersectsWith(rect)))
            {
                var found = false;
                foreach (var next in used.SelectMany(r => new[] { r.Top - height - 6, r.Bottom + 6 }).OrderBy(v => Math.Abs(v - top)))
                {
                    rect.Y = next;
                    if (next >= 4 && rect.Bottom <= h - 4 && !used.Any(r => r.IntersectsWith(rect))) { found = true; break; }
                }
                if (!found) continue;
            }
            used.Add(rect);
            if (o.Background > 0) dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(255 * o.Background), 10, 16, 25)), null, rect, 7, 7);
            var glyphs = txt.BuildGeometry(new Point(rect.X + width / 2 - txt.MaxTextWidth / 2, rect.Y + 6));
            if (o.Outline) dc.DrawGeometry(null, new Pen(Brushes.Black, Math.Max(2, font * .105)) { LineJoin = PenLineJoin.Round }, glyphs);
            dc.DrawGeometry((Brush)new BrushConverter().ConvertFromString(o.Color)!, null, glyphs);
        }
    }
}
