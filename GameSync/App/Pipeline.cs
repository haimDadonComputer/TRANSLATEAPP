using System.Diagnostics;
using System.Drawing.Imaging;
using TesseractOCR;
using TesseractOCR.Enums;
using Bitmap = System.Drawing.Bitmap;

namespace GameSync;

internal sealed class Recognizer : IDisposable
{
    readonly Engine engine = new(Path.Combine(AppContext.BaseDirectory, "tessdata"), Language.English, EngineMode.LstmOnly);
    public Observation[] Read(Bitmap b, RectI region, int index = 0)
    {
        using var stream = new MemoryStream();
        b.Save(stream, System.Drawing.Imaging.ImageFormat.Bmp);
        using var image = TesseractOCR.Pix.Image.LoadFromMemory(stream.ToArray());
        using var page = engine.Process(image, PageSegMode.Auto);
        List<Observation> output = [];
        foreach (var block in page.Layout)
        {
            if (block.BoundingBox is not { } box || string.IsNullOrWhiteSpace(block.Text)) continue;
            var raw = System.Text.RegularExpressions.Regex.Replace(block.Text, @"(^|[,.!?]\s+)\|(?=\s+[a-z])", "$1I");
            output.Add(new(raw, RectI.FromLTRB(region.X + box.X1, region.Y + box.Y1,
                region.X + box.X2, region.Y + box.Y2), block.Confidence, index));
        }
        return output.ToArray();
    }
    public void Dispose() => engine.Dispose();
}

// Compare strong local edges in the OCR box, ignoring uniform background shifts.
internal sealed record Fingerprint(RectI Box, (int X, int Y, int Dx, int Dy, int Sign)[] Edges)
{
    public static Fingerprint Create(Bitmap frame, RectI region, RectI box)
    {
        var crop = RectI.Intersect(region, box);
        List<(int, int, int, int, int)> edges = [];
        int step = Math.Max(1, (int)Math.Sqrt(crop.Width * crop.Height / 16000d));
        for (int y = 0; y < crop.Height - 2; y += step)
            for (int x = 0; x < crop.Width - 2; x += step)
            {
                int px = crop.X - region.X + x, py = crop.Y - region.Y + y;
                int a = frame.GetPixel(px, py).G;
                int dx = a - frame.GetPixel(px + 2, py).G, dy = a - frame.GetPixel(px, py + 2).G;
                if (Math.Abs(dx) > 65) edges.Add((x, y, 2, 0, Math.Sign(dx)));
                if (Math.Abs(dy) > 65) edges.Add((x, y, 0, 2, Math.Sign(dy)));
            }
        return new(crop, edges.ToArray());
    }
    public bool Current()
    {
        if (Edges.Length < 10) return false;
        using var b = Desktop.Read(Box);
        int same = 0;
        var tiles = new Dictionary<(int, int), (int Total, int Lost)>();
        foreach (var e in Edges)
        {
            bool match = (b.GetPixel(e.X, e.Y).G - b.GetPixel(e.X + e.Dx, e.Y + e.Dy).G) * e.Sign > 34;
            if (match) same++;
            var tile = (e.X / 16, e.Y / 16);
            var stats = tiles.GetValueOrDefault(tile);
            tiles[tile] = (stats.Total + 1, stats.Lost + (match ? 0 : 1));
        }
        return same >= Edges.Length * .94 && !tiles.Values.Any(t => t.Lost >= 8 && t.Lost > t.Total * .42);
    }
}

internal enum Phase { Ready, Starting, Running, Stopping, Fault }
internal sealed class Session(Dispatcher ui, Lexicon db, Action<Phase, string> report)
{
    CancellationTokenSource? stop;
    Task? work;
    Overlay? overlay;
    long generation;
    volatile Options options = new();
    public Phase Phase { get; private set; }
    internal event Action<Caption[], double, double, long>? Presented;
    public void Configure(Options value) => options = value;
    void State(Phase phase, string detail = "") { Phase = phase; report(phase, detail); }
    public void Start(Display d, RectI[] regions)
    {
        if (stop != null || regions.Length == 0) return;
        var id = ++generation;
        stop = new();
        State(Phase.Starting);
        try
        {
            overlay = new Overlay(d.Bounds);
            overlay.Open();
            var token = stop.Token;
            work = Task.Run(() => Loop(id, regions, token), token);
        }
        catch (Exception e) { Finish(e.Message); }
    }
    async Task Loop(long id, RectI[] regions, CancellationToken token)
    {
        try
        {
            using var ocr = new Recognizer();
            var tracker = new Tracker();
            await ui.InvokeAsync(() => { if (id == generation) State(Phase.Running); });
            Caption[] drawn = [];
            Options? last = null;
            while (!token.IsCancellationRequested)
            {
                var start = Stopwatch.GetTimestamp();
                var settings = options;
                List<Observation> blocks = [];
                Dictionary<RectI, Fingerprint> guards = [];
                for (int i = 0; i < regions.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    using var frame = Desktop.Read(regions[i]);
                    foreach (var block in ocr.Read(frame, regions[i], i))
                    {
                        blocks.Add(block);
                        guards[block.Box] = Fingerprint.Create(frame, regions[i], block.Box);
                    }
                }
                token.ThrowIfCancellationRequested();
                double recognitionMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var current = blocks.Where(b => guards[b.Box].Current()).ToArray();
                var lookupStart = Stopwatch.GetTimestamp();
                var captions = tracker.Step(current, db, settings);
                double lookupMs = Stopwatch.GetElapsedTime(lookupStart).TotalMilliseconds;
                var revision = db.Revision;
                if (last != settings || !drawn.SequenceEqual(captions))
                {
                    await ui.InvokeAsync(() =>
                    {
                        if (id != generation || token.IsCancellationRequested || db.Revision != revision || settings != options) return;
                        drawn = captions.Where(c => guards[c.Box].Current()).ToArray();
                        var paintStart = Stopwatch.GetTimestamp();
                        overlay?.Paint(drawn, settings);
                        Presented?.Invoke(drawn, recognitionMs, lookupMs, paintStart);
                        last = settings;
                    }, DispatcherPriority.Render, token);
                }
                var left = settings.Interval - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (left > 0) await Task.Delay(left, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { await ui.InvokeAsync(() => { if (id == generation) Finish(e is DllNotFoundException ? "חסרות ספריות OCR" : "הלכידה נכשלה. יש לבדוק את הצג ומצב התצוגה."); }); }
    }
    public async Task Stop()
    {
        if (stop == null) return;
        if (Phase == Phase.Stopping) { if (work != null) try { await work; } catch (OperationCanceledException) { } return; }
        generation++;
        State(Phase.Stopping);
        stop.Cancel();
        overlay?.Close(); overlay = null;
        if (work != null) try { await work; } catch (OperationCanceledException) { }
        Finish("");
    }
    void Finish(string error)
    {
        overlay?.Close(); overlay = null;
        stop?.Dispose(); stop = null; work = null;
        db.Visible([]);
        State(error == "" ? Phase.Ready : Phase.Fault, error);
    }
}
