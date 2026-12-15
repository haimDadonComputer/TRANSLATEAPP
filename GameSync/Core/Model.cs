using System.Drawing;

namespace GameSync.Core;

public record Area(string Name, double X, double Y, double Width, double Height)
{
    public Rectangle Pixels(Rectangle screen)
    {
        int Xp(double x) => screen.X + (int)Math.Round(Math.Clamp(x, 0, 1) * screen.Width);
        int Yp(double y) => screen.Y + (int)Math.Round(Math.Clamp(y, 0, 1) * screen.Height);
        return Rectangle.FromLTRB(Xp(X), Yp(Y), Xp(X + Width), Yp(Y + Height));
    }
    public static Area Full => new("כל המסך", 0, 0, 1, 1);
    public static Area Strip => new("פס כתוביות תחתון", .08, .68, .84, .30);
}

public record Options(double Size = 3, string Color = "#FFFFFF", bool Outline = true, double Background = .56,
    int Position = 0, bool Collect = true, bool Partial = false, int Speed = 1)
{
    public int Interval => Speed switch { 0 => 550, 2 => 100, _ => 250 };
}

public record Caption(string Text, Rectangle Box, long Version = 0);
