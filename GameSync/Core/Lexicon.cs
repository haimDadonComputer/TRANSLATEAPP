using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace GameSync.Core;

public record Entry(string Id, string Source, string He, long Hits, long Version, bool Locked, bool Whole, bool Review)
{
    public string State => Review ? "לבדיקה" : He == "" ? "חסר" : Locked ? "ידני" : "מתורגם";
}
public sealed partial class Lexicon : IDisposable
{
    readonly SqliteConnection db;
    readonly object gate = new();
    readonly Dictionary<string, Entry?> cache = new();
    readonly Queue<string> order = new();
    readonly Dictionary<string, string[]?> rules = new();
    readonly HashSet<string> deleted = new();
    public long Revision { get; private set; }
    public Lexicon(string path)
    {
        db = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        Run("""
            PRAGMA foreign_keys=ON;
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS words(
              n INTEGER PRIMARY KEY AUTOINCREMENT,id TEXT UNIQUE NOT NULL,k TEXT UNIQUE NOT NULL,
              src TEXT NOT NULL,he TEXT NOT NULL,hits INTEGER NOT NULL DEFAULT 0,ver INTEGER NOT NULL DEFAULT 1,
              locked INTEGER NOT NULL DEFAULT 0,whole INTEGER NOT NULL DEFAULT 0,review INTEGER NOT NULL DEFAULT 0,
              broad TEXT NOT NULL,pattern TEXT,ctx TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS search ON words(broad);
            CREATE VIRTUAL TABLE IF NOT EXISTS substrings USING fts5(broad,he,content='words',content_rowid='n',tokenize='trigram');
            CREATE TRIGGER IF NOT EXISTS new_word AFTER INSERT ON words BEGIN
              INSERT INTO substrings(rowid,broad,he) VALUES(new.n,new.broad,new.he);
            END;
            CREATE TRIGGER IF NOT EXISTS delete_word AFTER DELETE ON words BEGIN
              INSERT INTO substrings(substrings,rowid,broad,he) VALUES('delete',old.n,old.broad,old.he);
            END;
            CREATE TRIGGER IF NOT EXISTS edit_word AFTER UPDATE OF broad,he ON words BEGIN
              INSERT INTO substrings(substrings,rowid,broad,he) VALUES('delete',old.n,old.broad,old.he);
              INSERT INTO substrings(rowid,broad,he) VALUES(new.n,new.broad,new.he);
            END;
            CREATE INDEX IF NOT EXISTS templates ON words(pattern) WHERE pattern IS NOT NULL;
            CREATE INDEX IF NOT EXISTS missing ON words(hits DESC,n) WHERE he='' AND review=0;
            CREATE INDEX IF NOT EXISTS checkRows ON words(n) WHERE review=1;
            CREATE TABLE IF NOT EXISTS aliases(k TEXT PRIMARY KEY,id TEXT REFERENCES words(id) ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS splits(k TEXT PRIMARY KEY,pieces TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS variables(id TEXT,slot INTEGER,value TEXT,hits INTEGER,PRIMARY KEY(id,slot));
            CREATE TABLE IF NOT EXISTS batches(batch TEXT,id TEXT,ver INTEGER,src TEXT,context TEXT,done INTEGER DEFAULT 0,
              PRIMARY KEY(batch,id));
            CREATE INDEX IF NOT EXISTS pending ON batches(id,ver,done);
            CREATE TABLE IF NOT EXISTS undo(seq INTEGER PRIMARY KEY AUTOINCREMENT,op TEXT,id TEXT,batch TEXT,afterVer INTEGER,he TEXT,review INTEGER);
            """);
    }
    public void Dispose() { lock (gate) db.Dispose(); }
    SqliteCommand Command(string sql, params object?[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = transaction;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
        return cmd;
    }
    int Run(string sql, params object?[] args) { using var c = Command(sql, args); return c.ExecuteNonQuery(); }
    object? One(string sql, params object?[] args) { using var c = Command(sql, args); return c.ExecuteScalar(); }
    List<T> Rows<T>(string sql, Func<SqliteDataReader, T> read, params object?[] args)
    {
        using var c = Command(sql, args);
        using var r = c.ExecuteReader();
        List<T> list = [];
        while (r.Read()) list.Add(read(r));
        return list;
    }
    SqliteTransaction? transaction;
    T Write<T>(Func<T> action)
    {
        lock (gate)
        {
            using var tx = db.BeginTransaction();
            transaction = tx;
            try { var value = action(); tx.Commit(); return value; }
            catch { cache.Clear(); rules.Clear(); order.Clear(); throw; }
            finally { transaction = null; }
        }
    }
    const string Fields = "id,src,he,hits,ver,locked,whole,review";
    static Entry Read(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7));
    static string Uid(string prefix) => prefix + Guid.NewGuid().ToString("N");
    void Changed(string key)
    {
        cache.Remove(key);
        rules.Remove(key);
        Revision++;
    }
    Entry? FindKey(string key)
    {
        if (cache.TryGetValue(key, out var e)) return e;
        e = Rows($"SELECT {Fields} FROM words WHERE k=$0", Read, key).FirstOrDefault();
        while (order.Count >= 4096) cache.Remove(order.Dequeue());
        order.Enqueue(key);
        return cache[key] = e;
    }
    public Entry? Find(string source) { lock (gate) return FindKey(Text.Key(source)); }
    Entry? ById(string id) => Rows($"SELECT {Fields} FROM words WHERE id=$0", Read, id).FirstOrDefault();
    public long Count { get { lock (gate) return (long)One("SELECT count(*) FROM words")!; } }
    public record Row(long Cursor, Entry Item);
    public List<Row> Page(long cursor = 0, string query = "", int filter = 0, int take = 100)
    {
        lock (gate)
        {
            var where = filter switch { 1 => " AND he='' AND review=0", 2 => " AND he<>'' AND review=0", 3 => " AND review=1", 4 => " AND locked=1", _ => "" };
            var q = Text.Broad(query);
            if (q.Length >= 3)
            {
                where += " AND n IN (SELECT rowid FROM substrings WHERE substrings MATCH $2 AND rowid>$0)";
                q = "\"" + q.Replace("\"", "\"\"") + "\"";
            }
            else if (q != "") where += " AND (instr(broad,$2)>0 OR instr(he,$2)>0)";
            return Rows($"SELECT {Fields},n FROM words WHERE n>$0 {where} ORDER BY n LIMIT $1",
                r => new Row(r.GetInt64(8), Read(r)), cursor, take, q);
        }
    }
    public Entry Save(string source, string translation, bool whole = false, Entry? old = null) => Write(() =>
    {
        var key = Text.Key(source);
        var he = Text.Clean(translation);
        if (key.Length is 0 or > 1000 || he.Length > 2000 || (he != "" && !Text.Tokens(key).SequenceEqual(Text.Tokens(he))))
            throw new ArgumentException("מקור או תרגום לא תקין. יש לשמור את המשתנים.");
        if (FindKey(key) is Entry dupe && dupe.Id != old?.Id) throw new ArgumentException("המקור כבר במילון.");
        var id = old?.Id ?? Uid("s_");
        object? pattern = Text.Tokens(key).Length > 0 ? Text.Pattern(key) : null;
        if (old == null)
            Run("INSERT INTO words(id,k,src,broad,he,locked,whole,pattern) VALUES($0,$1,$1,$2,$3,1,$4,$5)", id, key, Text.Broad(key), he, whole, pattern);
        else
        {
            if (Run("UPDATE words SET k=$1,src=$1,broad=$2,he=$3,locked=1,whole=$4,pattern=$5,ver=ver+1,review=0 WHERE id=$0 AND ver=$6",
                id, key, Text.Broad(key), he, whole, pattern, old.Version) == 0) throw new InvalidOperationException("הרשומה השתנתה. יש לפתוח מחדש.");
            Changed(old.Source);
            if (old.Source != key)
            {
                Run("INSERT OR REPLACE INTO aliases VALUES($0,$1)", old.Source, id);
                Run("DELETE FROM splits WHERE k=$0", old.Source);
            }
        }
        Run("DELETE FROM aliases WHERE k=$0", key);
        deleted.Remove(key);
        if (whole) Run("DELETE FROM splits WHERE k=$0", key);
        Changed(key);
        return FindKey(key)!;
    });
    public void Remove(Entry e) => Write(() =>
    {
        if (Run("DELETE FROM words WHERE id=$0 AND ver=$1", e.Id, e.Version) == 0) throw new InvalidOperationException("הרשומה השתנתה.");
        Run("DELETE FROM variables WHERE id=$0", e.Id);
        Run("DELETE FROM splits WHERE k=$0", e.Source);
        deleted.Add(e.Source);
        Changed(e.Source);
        return true;
    });
    public void Divide(string value, string[] parts) => Write(() =>
    {
        var key = Text.Key(value);
        var clean = parts.Select(Text.Clean).ToArray();
        Text.Split(key, manual: clean);
        Run("INSERT OR REPLACE INTO splits VALUES($0,$1)", key, JsonSerializer.Serialize(clean));
        Run("UPDATE words SET whole=0,ver=ver+1 WHERE k=$0", key);
        Run("DELETE FROM words WHERE k=$0 AND he='' AND locked=0", key);
        Changed(key);
        foreach (string part in clean) if (FindKey(part) == null) AddMissing(part, key, false);
        return true;
    });
    void AddMissing(string key, string context, bool review)
    {
        Run("INSERT OR IGNORE INTO words(id,k,src,broad,he,ctx,review) VALUES($0,$1,$1,$2,'',$3,$4)",
            Uid("s_"), key, Text.Broad(key), context[..Math.Min(240, context.Length)], review);
        Changed(key);
    }

    public void Visible(IEnumerable<string> sources)
    {
        lock (gate)
        {
            var all = sources.ToArray();
            deleted.RemoveWhere(k => !all.Any(s => s.Contains(k, StringComparison.Ordinal)));
        }
    }
    Entry? Resolve(string key)
    {
        var e = FindKey(key);
        if (e != null) return e;
        return One("SELECT id FROM aliases WHERE k=$0", key) is string alias ? ById(alias) : null;
    }

    // Evaluate only contiguous safe clauses. The dictionary retains complete
    // phrases; neither the index nor the database contains generated substrings.
    (Piece[] Items, bool Ambiguous) Cover(Piece[] input)
    {
        if (input.Length < 3 || input.Length > 16) return (input, false);
        var best = new (int Score, Piece[] Parts, bool Tie)[input.Length + 1];
        best[^1] = (0, [], false);
        for (int i = input.Length - 1; i >= 0; i--)
        {
            best[i] = (int.MinValue, [], false);
            for (int j = i; j < input.Length; j++)
            {
                var piece = new Piece(string.Join(", ", input[i..(j + 1)].Select(x => x.Source)), input[j].Separator);
                var e = Resolve(piece.Source);
                bool approved = e is { He.Length: > 0, Review: false };
                if (i != j && !approved && e?.Whole != true) continue;
                int score = best[j + 1].Score + (j - i + 1) * ((e?.Whole == true ? 10000 : 0) + (approved ? 100 : 0)) - 1;
                if (score == best[i].Score) best[i].Tie = true;
                if (score > best[i].Score) best[i] = (score, [piece, .. best[j + 1].Parts], best[j + 1].Tie);
            }
        }
        return (best[0].Parts, best[0].Tie);
    }

    public string Translate(string value, Options options, HashSet<string> counted, bool suspect = false)
    {
        lock (gate)
        {
            var key = Text.Key(value);
            if (key.Length is 0 or > 1000) return "";
            if (!rules.TryGetValue(key, out var manual))
            {
                if (rules.Count >= 2048) rules.Clear();
                manual = rules[key] = One("SELECT pieces FROM splits WHERE k=$0", key) is string json ? JsonSerializer.Deserialize<string[]>(json) : null;
            }
            var exact = Resolve(key);
            var pieces = Text.Split(value, exact?.Whole == true || manual == null && exact?.He.Length > 0, manual);
            if (manual == null)
            {
                var cover = Cover(pieces);
                if (cover.Ambiguous)
                {
                    if (options.Collect && exact == null && !deleted.Contains(key)) AddMissing(key, value, true);
                    return "";
                }
                pieces = cover.Items;
            }
            string?[] result = new string?[pieces.Length];
            for (int i = 0; i < pieces.Length; i++)
            {
                string k = Text.PieceKey(pieces[i], pieces.Length);
                if (k.Length == 0 || deleted.Contains(k)) continue;
                var e = Resolve(k);
                string? filled = null;
                string[] values = [];
                bool ambiguous = false;
                if (e == null && k.Any(char.IsDigit))
                {
                    var matches = Rows($"SELECT {Fields} FROM words WHERE pattern=$0 AND he<>'' AND review=0 LIMIT 2", Read, Text.Pattern(k));
                    ambiguous = matches.Count > 1;
                    if (matches.Count == 1 && Text.Fill(matches[0].Source, matches[0].He, k, out var output, out values))
                    { e = matches[0]; filled = output; }
                }
                if (e == null && options.Collect)
                {
                    AddMissing(k, Text.Clean(value), suspect || ambiguous);
                    e = FindKey(k);
                }
                if (e == null) continue;
                if (counted.Add(e.Id))
                {
                    Run("UPDATE words SET hits=hits+1 WHERE id=$0", e.Id);
                    cache.Remove(e.Source);
                    for (int j = 0; j < values.Length; j++) Run("""
                        INSERT INTO variables VALUES($0,$1,$2,1)
                        ON CONFLICT(id,slot) DO UPDATE SET value=excluded.value,hits=hits+1
                        """, e.Id, j, values[j]);
                }
                if (!e.Review) result[i] = filled ?? e.He;
            }
            return Text.Compose(pieces, result, options.Partial);
        }
    }
}
