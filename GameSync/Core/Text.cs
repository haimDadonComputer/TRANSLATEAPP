using System.Text;
using System.Text.RegularExpressions;

namespace GameSync.Core;

public record Piece(string Source, string Separator = "")
{
    public string Key => Text.Key(Source);
}

public static class Text
{
    static readonly Regex Tail = new(@"[.!?,;:…]+$", RegexOptions.Compiled);
    static readonly Regex Clause = new(@"^(?:I|We|You|They|He|She|It|I['’](?:m|ll|ve|d))\s+[a-zA-Z']+\s+\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex Protected = new(@"\b(?:if|unless|when|though|because|while|since|until|not|never)\b|n't\b|[0-9""“”:\[\]{}]|\b[A-Z]\.|(?:^|\n)[–—-] ", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Number = new(@"(?<![\w.])\d+(?:[.,]\d+)?(?!\w)", RegexOptions.Compiled);
    static readonly Regex Token = new(@"\{[a-zA-Z_]\w*\}", RegexOptions.Compiled);
    public static string Clean(string value) => Regex.Replace(value.Normalize(NormalizationForm.FormC)
        .Replace('’', '\'').Replace('‘', '\'').Trim(), @"\s+", " ");
    public static (string Stem, string End) Parts(string value)
    {
        var s = Clean(value);
        var end = Tail.Match(s).Value;
        if (Regex.IsMatch(s, @"(?:\b[A-Z]\.){2,}$")) end = "";
        return (s[..(s.Length - end.Length)].TrimEnd(), end);
    }
    public static string Key(string s)
    {
        var (stem, end) = Parts(s);
        return stem + (end.Contains('?') ? "?" : "");
    }
    public static string Broad(string s) => Clean(s).ToUpperInvariant();
    public static string[] Tokens(string s) => Token.Matches(s).Select(m => m.Value).Order().ToArray();
    public static string Pattern(string s) => Number.Replace(Token.Replace(Key(s), "#"), "#");
    public static bool Fill(string source, string he, string actual, out string result, out string[] values)
    {
        values = Number.Matches(actual).Select(m => m.Value).ToArray();
        result = he;
        var tokens = Token.Matches(source);
        if (tokens.Count == 0 || tokens.Count != values.Length || Pattern(source) != Pattern(actual)
            || !Tokens(source).SequenceEqual(Tokens(he)) || Number.IsMatch(source)) return false;
        var map = new Dictionary<string, string>();
        for (int i = 0; i < values.Length; i++)
        {
            if (map.TryGetValue(tokens[i].Value, out var prior) && prior != values[i]) return false;
            map[tokens[i].Value] = values[i];
        }
        result = Token.Replace(he, m => map[m.Value]);
        return true;
    }

    public static Piece[] Split(string value, bool whole = false, string[]? manual = null)
    {
        var (stem, end) = Parts(value);
        if (manual != null)
        {
            var parts = new List<Piece>();
            int start = 0;
            foreach (var item in manual)
            {
                var offset = stem.IndexOf(item, start, StringComparison.Ordinal);
                if (offset < 0 || (parts.Count == 0 && offset != 0)) throw new ArgumentException("החלקים חייבים לשחזר את המקור.");
                if (parts.Count > 0)
                {
                    var gap = stem[start..offset];
                    if (!Regex.IsMatch(gap, @"^[\s,;:—–-]+$")) throw new ArgumentException("אפשר לפצל רק בין מילים.");
                    parts[^1] = parts[^1] with { Separator = gap };
                }
                parts.Add(new(item));
                start = offset + item.Length;
            }
            if (start != stem.Length || parts.Count < 2) throw new ArgumentException("יש להזין את כל החלקים.");
            parts[^1] = parts[^1] with { Separator = end };
            return parts.ToArray();
        }
        if (!whole && !end.Contains('?') && !Protected.IsMatch(value))
        {
            var items = Regex.Split(stem, @"\s*,+\s+");
            if (items.Length > 1 && items.All(x => Clause.IsMatch(x)))
                return items.Select((s, i) => new Piece(s, i == items.Length - 1 ? end : ", ")).ToArray();
        }
        return [new(stem, end)];
    }
    public static string PieceKey(Piece p, int count) => count == 1 ? Key(p.Source + p.Separator) : p.Key;
    public static string Compose(Piece[] pieces, string?[] translations, bool partial)
    {
        if (translations.All(string.IsNullOrWhiteSpace) || !partial && translations.Any(string.IsNullOrWhiteSpace)) return "";
        var result = new StringBuilder();
        for (int i = 0; i < pieces.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(translations[i]))
            {
                if (i == 0 || !string.IsNullOrWhiteSpace(translations[i - 1])) result.Append('…');
                if (i + 1 < pieces.Length && !string.IsNullOrWhiteSpace(translations[i + 1])) result.Append(' ');
                continue;
            }
            var he = Clean(translations[i]!);
            if (pieces[i].Separator.Length > 0) he = Parts(he).Stem;
            result.Append(he).Append(pieces[i].Separator);
        }
        return result.ToString();
    }
}
