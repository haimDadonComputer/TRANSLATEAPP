using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using GameSync;
using GameSync.Core;
using Application = System.Windows.Application;

internal static partial class Program
{
    [DllImport("user32")] static extern nint WindowFromPoint(Point pt);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("dwmapi")] static extern int DwmFlush();
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int z, int flags);
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Contains("target")) { Target(int.Parse(args[1])); return 0; }
            if (args.Contains("unit")) Units(); if (args.Contains("million")) Million();
            var app = new Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            if (args.Contains("desktop") || args.Contains("manual") || args.Contains("ui"))
            {
                app.Startup += async (_, _) =>
                {
                    int result = 0;
                    try
                    {
                        if (args.Contains("ui")) await Visuals(); if (args.Contains("desktop") || args.Contains("manual")) foreach (var screen in Display.All().Reverse()) await Probe(screen, args.Contains("manual"));
                    }
                    catch (Exception e) { Console.Error.WriteLine(e); result = 1; }
                    app.Shutdown(result);
                };
                return app.Run();
            }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    const string Sample = "I love eating, I love drinking and sleeping.";
    static void Target(int index)
    {
        var r = Fixture(Display.All()[index - 1]);
        using var f = new Form
        {
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            Bounds = r,
            BackColor = Color.FromArgb(18, 28, 44),
            TopMost = true,
            KeyPreview = true
        };
        using var font = new Font("Arial", 32, FontStyle.Bold, GraphicsUnit.Pixel);
        int x = 0;
        bool shown = true;
        f.Paint += (_, e) =>
        {
            e.Graphics.FillRectangle(Brushes.DarkSlateGray, x, 8, 50, 18);
            if (shown) TextRenderer.DrawText(e.Graphics, Sample, font, f.ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
        using var timer = new System.Windows.Forms.Timer { Interval = 33 };
        timer.Tick += (_, _) => { x = (x + 11) % f.Width; f.Invalidate(new Rectangle(0, 0, f.Width, 30)); };
        var counts = new Dictionary<string, int>();
        void Count(string kind)
        {
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
            Console.WriteLine($"{kind} {counts[kind]}");
        }
        f.MouseDown += (_, e) => Count("down " + e.Button);
        f.MouseUp += (_, e) => Count("up " + e.Button);
        f.MouseDoubleClick += (_, _) => Count("double");
        f.MouseMove += (_, e) => { if (e.Button != MouseButtons.None) Count("drag"); };
        f.MouseWheel += (_, _) => Count("wheel");
        f.KeyDown += (_, _) => Count("key");
        f.Shown += (_, _) => { f.BringToFront(); f.Update(); DwmFlush(); Console.WriteLine(f.Handle); };
        _ = Task.Run(() =>
        {
            while (Console.ReadLine() is string command)
            {
                f.BeginInvoke(new Action(() =>
                {
                    if (command == "move") timer.Start();
                    else if (command == "off" || command == "on")
                    {
                        shown = command == "on"; f.Refresh(); DwmFlush();
                        Console.WriteLine("frame " + Stopwatch.GetTimestamp());
                    }
                    else f.Close();
                }));
            }
        });
        System.Windows.Forms.Application.Run(f);
    }
    static Rectangle Fixture(Display d) => new(d.Bounds.Left + (d.Bounds.Width - 920) / 2, d.Bounds.Top + d.Bounds.Height / 2 - 100, 920, 200);
    static async Task Render()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        DwmFlush();
    }
    static async Task Probe(Display d, bool manual)
    {
        using var proc = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"target {d.Number}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        })!;
        var overlay = new Overlay(d.Bounds);
        try
        {
            var hwnd = nint.Parse((await proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12)))!);
            if (manual) _ = Task.Run(async () => { while (await proc.StandardOutput.ReadLineAsync() is string line) Console.WriteLine(line); });

            var area = Fixture(d);
            var pt = new Point(area.X + 460, area.Y + 100);
            SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x13);
            var timer = Stopwatch.StartNew();
            while (WindowFromPoint(pt) != hwnd && timer.ElapsedMilliseconds < 1500) await Render();
            Check(WindowFromPoint(pt) == hwnd, "external target " + d.Number);
            if (manual)
            {
                Console.WriteLine("BASELINE (overlay off). Exercise mouse and keyboard in target. Press Enter here.");
                await Task.Run(Console.ReadLine);
            }
            var focus = GetForegroundWindow();
            using var before = Desktop.Read(area);
            overlay.Open();
            overlay.Paint([new Caption("בדיקת מעבר קלט במרכז המסך", new Rectangle(pt.X - 100, pt.Y + 32, 200, 30))], new Options(Background: 1));
            await Render();
            Snapshot((System.Windows.FrameworkElement)overlay.Content, "output.png");
            Check(Desktop.Bounds(overlay) == d.Bounds, "physical bounds " + Desktop.Bounds(overlay));
            Check(GetForegroundWindow() == focus, "no activation");
            using var after = Desktop.Read(area);
            int changed = 0, miss = 0;
            for (int y = 64; y < 136; y++)
                for (int x = 270; x < 650; x++)
                {
                    if (before.GetPixel(x, y) != after.GetPixel(x, y)) changed++;
                    if (WindowFromPoint(new Point(area.X + x, area.Y + y)) != hwnd) miss++;
                }
            Check(changed == 0, "capture exclusion, changed pixels " + changed);
            Check(miss == 0, "cross-process hit test, misses " + miss);
            if (!manual)
            {
                await Roundtrip(proc, area, overlay);
                overlay.Close();
                if (Environment.GetCommandLineArgs().Contains("measure")) await Measure(d, proc, area);
            }
            if (manual)
            {
                Console.WriteLine("Exercise mouse and keyboard over Hebrew. Press Enter here to continue.");
                await Task.Run(Console.ReadLine);
            }
        }
        finally
        {
            overlay.Close();
            if (!proc.HasExited) await proc.StandardInput.WriteLineAsync("close");
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
        }
    }
}
