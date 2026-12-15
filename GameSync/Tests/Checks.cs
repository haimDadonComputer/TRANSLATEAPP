using System.IO;
using System.Diagnostics;
using GameSync;
using GameSync.Core;
using System.Text.Json;
using static GameSync.Core.Text;

internal static partial class Program
{
    const string First = "I love eating", Second = "I love drinking and sleeping";
    const string He1 = "אני אוהב לאכול", He2 = "אני אוהב לשתות וגם לישון", Both = He1 + ", " + He2 + ".";
    static string Answer(Batch b, params int[] indices) => JsonSerializer.Serialize(new
    {
        schema = 1,
        batch_id = b.BatchId,
        items = indices.Select(i => new { id = b.Items[i].Id, he = b.Items[i].Source == First ? He1 : He2, review = false })
    });
    static void Units()
    {
        using var db = new Lexicon(":memory:");
        var opt = new Options();
        var tracker = new Tracker();
        var box = new Rectangle(0, 0, 500, 40);
        Observation a = new(Sample, box, 95);
        for (int i = 0; i < 500; i++) tracker.Step([a, a with { Region = 1 }], db, opt);
        Check(db.Count == 2 && db.Page().All(r => r.Item.Hits == 1), "500 overlapping frames counted once");
        var batch = db.Prepare();
        db.Export(batch);
        Check(db.Prepare().Items.Length == 0, "pending excluded");
        Check(db.Inspect(Answer(batch, 1, 1)).Rows.All(r => !r.Allowed), "duplicates");
        Check(db.Apply(db.Inspect(Answer(batch, 1))) == 1 && db.Resume(batch.BatchId).Items.Length == 1, "partial");
        var left = db.Resume(batch.BatchId);
        db.Export(left);
        Check(db.Apply(db.Inspect(Answer(batch, 1, 0))) == 1 && db.Apply(db.Inspect(Answer(batch, 1, 0))) == 0, "reverse and replay");
        Check(tracker.Step([a], db, opt).Single().Text == Both, "live refresh");
        for (int i = 0; i < 1000; i++)
        {
            var end = new string('.', i % 5 + 1);
            var sentence = Sample.Replace(" ", new string(' ', i + 1)).TrimEnd('.') + end;
            if (db.Translate(sentence, opt, []) != Both.TrimEnd('.') + end) throw new Exception("punctuation " + i);
        }
        Check(db.Count == 2, "1000 variations");
        const string next = "I love eating, I love reading.";
        Check(db.Translate(next, opt, []) == "" && db.Count == 3 && db.Translate(next, opt with { Partial = true }, []) == He1 + ", …", "reuse and partial");
        Check(tracker.Step([a with { Text = next }], db, opt).Length == 0 && tracker.Step([], db, opt).Length == 0, "replace then clear");
        Check(new[] { "Let's eat, Grandma!", "New York, NY", "If you leave, I'll wait.", "Don't move, I am here." }.All(s => Split(s).Length == 1), "protected boundaries");
        Check(Key("can't") != Key("cant") && Key("US") != Key("us") && Key("3.5") != Key("35") && Key("Stop?") != Key("Stop."), "distinct meanings");
        var pending = db.Prepare(); db.Export(pending);
        var preview = db.Inspect(Answer(pending, 0));
        db.Save("I love reading", "קריאה", old: db.Find("I love reading"));
        Check(db.Apply(preview) == 0, "manual wins race");
        var backup = Path.GetTempFileName();
        try
        {
            db.Divide("Run now", ["Run", "now"]);
            db.Backup(backup);
            using var copy = new Lexicon(":memory:");
            Check(copy.Restore(backup, true) == db.Count && copy.Find(First)?.He == He1, "backup restore");
        }
        finally { File.Delete(backup); }
        db.Save("Gain {amount} coins", "קיבלת {amount} מטבעות");
        Check(db.Translate("Gain 70 coins.", opt, []) == "קיבלת 70 מטבעות.", "template");
        db.Remove(db.Find(First)!);
        Check(db.Translate(Sample, opt, []) == "" && db.Find(First) == null, "delete while visible");
        db.Visible([]);
        Parallel.For(0, 20, _ => db.Translate(First, opt, []));
        Check(db.Find(First)?.Hits == 20, "parallel observations");
        var mapped = db.Map(Lexicon.External("en,il\n\"Hello, Tom\",שלום", true), "en", "il");
        Check(db.Apply(mapped) == 1 && db.Undo() == 1 && db.Find("Hello, Tom") == null, "CSV and undo");
        db.Save("Coln", "מטבע");
        db.Save("Coin", "מטבע", true, db.Find("Coln"));
        Check(db.Translate("Coln", opt, []) == "מטבע", "OCR correction alias");
        db.Save("I love eating, I love reading", "אני אוהב לאכול ולקרוא", true, db.Find("I love eating, I love reading"));
        Check(db.Translate("I love eating, I love reading, I love drinking and sleeping.", opt, []) == "אני אוהב לאכול ולקרוא, " + He2 + ".", "locked phrase inside larger caption");
        Check(db.Page(query: "מטבע").Count >= 1 && db.Page(query: "Coin").Select(x => x.Item.Source).Order().SequenceEqual(new[] { "Coin", "Gain {amount} coins" }), "bilingual index");
        var invalid = false;
        try { db.Inspect("{broken"); } catch (JsonException) { invalid = true; }
        Check(invalid, "malformed JSON");
        using var race = new Lexicon(":memory:");
        race.Translate(Sample, opt, []);
        var request = race.Prepare();
        race.Export(request);
        race.Apply(race.Inspect(Answer(request, 0, 1)));
        race.Save(First, "נעול", old: race.Find(First));
        Check(race.Undo() == 1 && race.Find(First)?.He == "נעול" && race.Resume(request.BatchId).Items.Length == 1, "undo respects subsequent edit");
        var locked = race.Find(First)!;
        var single = race.Prepare(selected: [locked]); race.Export(single);
        Check(race.Apply(race.Inspect(Answer(single, 0))) == 0, "explicit batch cannot overwrite manual text");
        Check(race.Translate("Never save me", opt with { Collect = false }, []) == "" && race.Find("Never save me") == null, "no collection");
        foreach (var change in new[] { "I cannot go", "Press [A]", "Press [B]", "You have 35", "You have 3.5" })
            Check(tracker.Step([new Observation(change, box, 96)], race, opt).Length == 0, "no stale caption after " + change);
        Check(Area.Strip.Pixels(new(-1920, -1080, 1920, 1080)).Left < 0, "negative coordinates");
    }
    static async Task Roundtrip(Process proc, Rectangle area, Overlay overlay)
    {
        await proc.StandardInput.WriteLineAsync("move");
        using var db = new Lexicon(":memory:");
        using var engine = await Task.Run(() => new Recognizer());
        var tracker = new Tracker();
        for (int i = 0; i < 3; i++)
        {
            using var frame = Desktop.Read(area);
            var read = await Task.Run(() => engine.Read(frame, area));
            Console.WriteLine($"blocks {read.Length} / {string.Join(",", read.Select(b => $"{b.Text.Length} {b.Confidence}"))}");

            Check(read.Length == 1 && Clean(read[0].Text) == Sample, "OCR from screen pixels");
            Check(Fingerprint.Create(frame, area, read[0].Box).Current(), "edge validation");
            var captions = tracker.Step(read, db, new Options());
            if (i == 1)
            {
                Check(captions.Length == 0 && db.Count == 2, "untranslated");
                var batch = db.Prepare();
                db.Export(batch);
                Check(db.Apply(db.Inspect(Answer(batch, 1, 0))) == 2, "reply accepted");
            }
            if (i == 2)
            {
                Check(captions.Single().Text == Both, "complete Hebrew");
                overlay.Paint(captions, new Options());
                await Render();
            }
        }
    }
}
