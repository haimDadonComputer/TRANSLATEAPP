using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;
using GameSync.Core;

internal static partial class Program
{
    static void Stats(string label, List<double> ms)
    {
        if (ms.Count == 0) throw new Exception("No samples for " + label);
        ms.Sort();
        Console.WriteLine($"{label} n={ms.Count} median={ms[(ms.Count - 1) / 2]:F3} ms p95={ms[(int)Math.Ceiling(.95 * ms.Count) - 1]:F3} ms");
    }
    static void Million()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var db = new Lexicon(path);
            using (var conn = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                conn.Open();
                using var sql = conn.CreateCommand();
                sql.CommandText = """
                    WITH RECURSIVE inputs(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM inputs WHERE n<1000000)
                    INSERT INTO words(id,k,src,broad,he) SELECT 's_'||n,'Pick up '||n,'Pick up '||n,
                    'PICK UP '||n,'איסוף '||n FROM inputs;
                    """;
                sql.ExecuteNonQuery();
            }
            Check(db.Count == 1000000, "million synthetic entries");
            List<double> exact = [], search = [];
            for (int i = 1; i <= 100; i++)
            {
                int id = 900000 + i * 991;
                long start = Stopwatch.GetTimestamp();
                var item = db.Find("Pick up " + id);
                exact.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                start = Stopwatch.GetTimestamp();
                var found = db.Page(0, (i % 2 == 0 ? "איסוף " : "up ") + id);
                search.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                if (item == null || found.Single().Item.Id != item.Id) throw new Exception("index mismatch");
            }
            Stats("exact", exact); Stats("English/Hebrew text search", search);
        }
        finally { File.Delete(path); }
    }
}
