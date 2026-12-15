using System.Drawing;

namespace GameSync.Core;

public record Observation(string Text, Rectangle Box, double Confidence, int Region = 0);
public sealed class Tracker
{
    sealed class Track(Observation first, long version)
    {
        public readonly HashSet<string> Counted = [];
        public Observation Seen = first;
        public int Reads;
        public long Version = version;
    }
    List<Track> active = [];
    long version;
    static bool SamePlace(Rectangle a, Rectangle b)
    {
        var overlap = Rectangle.Intersect(a, b);
        return overlap.Width * overlap.Height > .5 * Math.Min(a.Width * a.Height, b.Width * b.Height);
    }
    public Caption[] Step(IEnumerable<Observation> blocks, Lexicon db, Options options)
    {
        List<Track> next = [];
        List<Caption> output = [];
        foreach (var block in blocks.OrderByDescending(b => b.Confidence))
        {
            var text = Text.Clean(block.Text);
            if (text.Length < 2 || !text.Any(char.IsAsciiLetter) || block.Confidence < 40) continue;
            if (next.Any(t => SamePlace(t.Seen.Box, block.Box))) continue;
            var old = active.FirstOrDefault(t => Text.Key(t.Seen.Text) == Text.Key(text) && SamePlace(t.Seen.Box, block.Box));
            var track = old ?? new Track(block, ++version);
            active.Remove(track);
            track.Seen = block;
            track.Reads++;
            next.Add(track);
            bool suspect = block.Confidence < 72;
            if (track.Reads < (suspect ? 4 : 2)) continue;
            var he = db.Translate(block.Text, options, track.Counted, suspect);
            if (he != "") output.Add(new(he, block.Box, track.Version));
        }
        active = next;
        db.Visible(next.Select(t => t.Seen.Text));
        return output.ToArray();
    }
}
