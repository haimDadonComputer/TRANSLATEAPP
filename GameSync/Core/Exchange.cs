using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.VisualBasic.FileIO;

namespace GameSync.Core;

public record RequestItem(string Id, string Source, string? Context, [property: JsonIgnore] long Version);
public record Batch(int Schema, string BatchId, RequestItem[] Items);
public record Decision(string Id, string Source, string He, string Status, long Version = 0, bool Review = false)
{
    public bool Approved { get; set; } = Status == "תקין";
    public bool Allowed => Status is "תקין" or "לבדיקה";
}
public record Preview(string Batch, List<Decision> Rows, int Remaining = 0);
public sealed partial class Lexicon
{
    public static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public Batch Prepare(int size = 100, bool context = false, IEnumerable<Entry>? selected = null)
    {
        lock (gate)
        {
            if (size is < 1 or > 5000) throw new ArgumentException("גודל אצווה בין 1 ל־5000.");
            RequestItem Item(SqliteDataReader r) => new(r.GetString(0), r.GetString(1),
                context && r.GetString(2) != "" ? r.GetString(2) : null, r.GetInt64(3));
            var rows = selected == null ? Rows("""
                SELECT id,src,ctx,ver FROM words w WHERE he='' AND review=0
                AND NOT EXISTS(SELECT 1 FROM batches b WHERE b.id=w.id AND b.ver=w.ver AND done=0)
                ORDER BY hits DESC,n LIMIT $0
                """, Item, size) : selected.DistinctBy(e => e.Id).Take(size)
                .SelectMany(e => Rows("SELECT id,src,ctx,ver FROM words WHERE id=$0", Item, e.Id)).ToList();
            return new(1, Uid("b_"), rows.ToArray());
        }
    }
    public string Export(Batch batch) => Write(() =>
    {
        foreach (var item in batch.Items)
        {
            var current = ById(item.Id);
            if (current?.Version != item.Version || current.Source != item.Source) throw new InvalidOperationException("רשומה השתנתה. יש להכין אצווה חדשה.");
            Run("INSERT OR IGNORE INTO batches(batch,id,ver,src,context) VALUES($0,$1,$2,$3,$4)", batch.BatchId, item.Id, item.Version, item.Source, item.Context);
        }
        return JsonSerializer.Serialize(batch, Format);
    });
    public List<string> OpenBatches()
    {
        lock (gate) return Rows("SELECT DISTINCT batch FROM batches b JOIN words w ON b.id=w.id AND b.ver=w.ver WHERE done=0", r => r.GetString(0));
    }
    public Batch Resume(string batch)
    {
        lock (gate) return new(1, batch, Rows("""
            SELECT b.id,b.src,context,b.ver FROM batches b JOIN words w ON w.id=b.id AND w.ver=b.ver
            WHERE batch=$0 AND done=0
            """, r => new RequestItem(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt64(3)), batch).ToArray());
    }
    public static string Load(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("הקובץ גדול מ־16 MB.");
        return File.ReadAllText(path, new System.Text.UTF8Encoding(false, true));
    }
    static void FieldsOnly(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(names.Order()))
            throw new InvalidDataException("שדות JSON לא תקינים.");
    }
    public Preview Inspect(string json)
    {
        if (json.Length > 16 * 1024 * 1024) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        FieldsOnly(root, "schema", "batch_id", "items");
        var batch = root.GetProperty("batch_id").GetString() ?? "";
        var items = root.GetProperty("items");
        if (root.GetProperty("schema").GetInt32() != 1 || items.GetArrayLength() > 10000) throw new InvalidDataException("מבנה אצווה לא נתמך.");
        lock (gate)
        {
            var known = Rows("SELECT id,src,ver,done FROM batches WHERE batch=$0", r =>
                (Id: r.GetString(0), Source: r.GetString(1), Version: r.GetInt64(2), Done: r.GetBoolean(3)), batch).ToDictionary(x => x.Id);
            if (known.Count == 0) throw new InvalidDataException("מזהה האצווה אינו מוכר.");
            var ids = items.EnumerateArray().GroupBy(i => i.GetProperty("id").GetString() ?? "").ToDictionary(g => g.Key, g => g.Count());
            List<Decision> rows = [];
            foreach (var item in items.EnumerateArray())
            {
                FieldsOnly(item, "id", "he", "review");
                string id = item.GetProperty("id").GetString() ?? throw new InvalidDataException();
                string he = Text.Clean(item.GetProperty("he").GetString() ?? throw new InvalidDataException());
                bool review = item.GetProperty("review").GetBoolean();
                var exists = known.TryGetValue(id, out var k);
                var e = exists ? ById(id) : null;
                string status = !exists ? "מזהה זר" : ids[id] > 1 ? "כפול" : k.Done ? "כבר נקלט" : e == null || e.Version != k.Version ? "גרסה ישנה" :
                    e.Locked && e.He != "" ? "נעול" : he.Length > 2000 || !Text.Tokens(e.Source).SequenceEqual(Text.Tokens(he)) ? "משתנים או אורך שגויים" :
                    review || !Regex.IsMatch(he, @"[\u05d0-\u05ea]") || !Literals(e.Source).SequenceEqual(Literals(he)) ? "לבדיקה" : "תקין";
                rows.Add(new(id, k.Source ?? "", he, status, k.Version, status == "לבדיקה"));
            }
            return new(batch, rows, known.Values.Count(k => !k.Done && !ids.ContainsKey(k.Id)));
        }
    }
    static IEnumerable<string> Literals(string s) => Regex.Matches(s, @"\d+(?:[.]\d+)?|\[[^\]]+\]").Select(m => m.Value).Order();
    public int Apply(Preview preview) => Write(() =>
    {
        int count = 0;
        string op = Uid("u_");
        foreach (var row in preview.Rows.Where(x => x.Allowed && x.Approved))
        {
            if (preview.Batch == "")
            {
                if (Find(row.Source) != null) continue;
                var k = Text.Key(row.Source);
                var id = Uid("s_");
                Run("INSERT INTO words(id,k,src,broad,he,locked) VALUES($0,$1,$1,$2,$3,1)", id, k, Text.Broad(k), row.He);
                Run("INSERT INTO undo(op,id,batch,afterVer,he,review) VALUES($0,$1,'',1,'',0)", op, id);
                Changed(k); count++;
                continue;
            }
            var e = ById(row.Id);
            if (e == null || e.Version != row.Version || e.Locked && e.He != "") continue;
            if (Run("UPDATE batches SET done=1 WHERE batch=$0 AND id=$1 AND ver=$2 AND done=0", preview.Batch, e.Id, e.Version) == 0) continue;
            Run("INSERT INTO undo(op,id,batch,afterVer,he,review) VALUES($0,$1,$2,$3,$4,$5)", op, e.Id, preview.Batch, e.Version + 1, e.He, e.Review);
            Run("UPDATE words SET he=$1,review=$2,ver=ver+1 WHERE id=$0", e.Id, row.He, row.Review);
            Changed(e.Source);
            count++;
        }
        return count;
    });
    public int Undo() => Write(() =>
    {
        var op = One("SELECT op FROM undo ORDER BY seq DESC LIMIT 1") as string;
        if (op == null) return 0;
        int count = 0;
        foreach (var row in Rows("SELECT id,batch,afterVer,he,review FROM undo WHERE op=$0", r =>
            (Id: r.GetString(0), Batch: r.GetString(1), Version: r.GetInt64(2), He: r.GetString(3), Review: r.GetBoolean(4)), op))
        {
            var e = ById(row.Id);
            if (e == null || e.Version != row.Version) continue;
            if (row.Batch == "") Run("DELETE FROM words WHERE id=$0", row.Id);
            else
            {
                Run("UPDATE words SET ver=ver+1,he=$1,review=$2 WHERE id=$0", row.Id, row.He, row.Review);
                Run("UPDATE batches SET done=0,ver=$2 WHERE batch=$0 AND id=$1", row.Batch, row.Id, e.Version + 1);
            }
            Changed(e.Source); count++;
        }
        Run("DELETE FROM undo WHERE op=$0", op);
        return count;
    });

    public static List<Dictionary<string, string>> External(string text, bool csv)
    {
        if (!csv)
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.EnumerateArray().Select(obj => obj.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(p => p.Name, p => p.Value.GetString()!)).ToList();
        }
        using var parser = new TextFieldParser(new StringReader(text));
        parser.SetDelimiters(",");
        var headers = parser.ReadFields() ?? throw new InvalidDataException();
        List<Dictionary<string, string>> result = [];
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields()!;
            if (fields.Length != headers.Length) throw new InvalidDataException("שורה לא תקינה.");
            result.Add(headers.Zip(fields).ToDictionary(x => x.First, x => x.Second));
        }
        return result;
    }
    public Preview Map(List<Dictionary<string, string>> data, string source, string translation)
    {
        if (source == translation) throw new InvalidDataException("יש לבחור שני שדות שונים.");
        var seen = new HashSet<string>();
        return new("", data.Select(d =>
        {
            var k = Text.Key(d.GetValueOrDefault(source, ""));
            var he = Text.Clean(d.GetValueOrDefault(translation, ""));
            var state = k.Length is 0 or > 1000 || he.Length > 2000 || he != "" && !Text.Tokens(k).SequenceEqual(Text.Tokens(he)) ? "לא תקין" :
                !seen.Add(k) ? "כפול" : Find(k) != null ? "כבר קיים" : "תקין";
            return new Decision("", k, he, state);
        }).ToList());
    }
    public void Backup(string path)
    {
        lock (gate)
        {
            using var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            dest.Open(); db.BackupDatabase(dest);
        }
    }
    public long Restore(string path, bool apply)
    {
        lock (gate)
        {
            using var src = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
            src.Open();
            using var c = src.CreateCommand();
            c.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA integrity_check;";
            if (c.ExecuteScalar()?.ToString() != "ok") throw new InvalidDataException();
            c.CommandText = "SELECT type,name,sql FROM sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%' ORDER BY name";
            using (var reader = c.ExecuteReader())
            {
                var schema = Rows(c.CommandText, r => r.GetString(2));
                int i = 0;
                while (reader.Read()) if (i >= schema.Count || reader.GetString(2) != schema[i++]) throw new InvalidDataException("מבנה גיבוי לא מתאים.");
                if (i != schema.Count) throw new InvalidDataException("גיבוי חסר.");
            }
            c.CommandText = "SELECT count(*) FROM words";
            var count = (long)c.ExecuteScalar()!;
            if (apply) { src.BackupDatabase(db); cache.Clear(); rules.Clear(); order.Clear(); deleted.Clear(); Revision++; }
            return count;
        }
    }
}
