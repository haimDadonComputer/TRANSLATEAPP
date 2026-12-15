using System.Diagnostics;
using System.Windows.Threading;
using GameSync;
using GameSync.Core;

internal static partial class Program
{
    static async Task Measure(Display display, Process proc, Rectangle area)
    {
        using var db = new Lexicon(":memory:");
        db.Save(First, He1); db.Save(Second, He2);
        var session = new Session(Dispatcher.CurrentDispatcher, db, (phase, error) =>
        {
            if (phase == Phase.Fault) Console.WriteLine(error);
        });
        var self = Process.GetCurrentProcess();
        List<double> ocr = [], search = [], paint = [], total = [];
        int miss = 0, wrong = 0;
        var signal = new TaskCompletionSource<long>();
        bool expected = false;
        async Task<long> Show(bool visible)
        {
            expected = visible;
            signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await proc.StandardInput.WriteLineAsync(visible ? "on" : "off");
            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(4));
                if (line == null) throw new Exception("fixture lost");
                if (line.StartsWith("frame ")) return long.Parse(line[6..]);
            }
        }
        session.Presented += async (captions, a, b, start) =>
        {
            var completion = signal;
            bool visible = expected;
            if ((captions.Length > 0) != visible) return;
            if (visible && captions[0].Text != Both) wrong++;
            await Render();
            if (visible)
            {
                ocr.Add(a); search.Add(b); paint.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            completion.TrySetResult(Stopwatch.GetTimestamp());
        };
        using (var original = Desktop.Read(area))
        {
            var caption = await Task.Run(() => { using var engine = new Recognizer(); return engine.Read(original, area).Single(); });
            var stamp = Fingerprint.Create(original, area, caption.Box);
            await Show(false);
            Check(!stamp.Current(), "rejected obsolete OCR after disappearance");
        }
        session.Start(display, [area]);
        try
        {
            await signal.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var cpu = self.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 12; i++)
            {
                var t = await Show(true);
                try
                {
                    var done = await signal.Task.WaitAsync(TimeSpan.FromSeconds(4));
                    total.Add(Stopwatch.GetElapsedTime(t, done).TotalMilliseconds);
                }
                catch (TimeoutException) { miss++; }
                await Show(false);
                if (miss == 0) await signal.Task.WaitAsync(TimeSpan.FromSeconds(4));
            }
            self.Refresh();
            Console.WriteLine($"CPU {(self.TotalProcessorTime - cpu) / clock.Elapsed / Environment.ProcessorCount:P2} WS {self.WorkingSet64 / 1048576} MiB misses={miss}/12 false={wrong}");
            Stats("capture + OCR + fingerprint", ocr); Stats("tracker + lookup", search); Stats("paint to DwmFlush", paint); Stats("appearance to Hebrew", total);
            Check(miss == 0 && wrong == 0, "fixture samples");
        }
        finally { await session.Stop(); }
        int handles = self.HandleCount;
        for (int i = 0; i < 20; i++)
        {
            session.Start(display, [area]); session.Start(display, [area]);
            await session.Stop();
            if (session.Phase != Phase.Ready) throw new Exception("stop");
        }
        await Render();
        self.Refresh();
        Check(session.Phase == Phase.Ready, "20 restarts. handles " + handles + " -> " + self.HandleCount);
    }
}
