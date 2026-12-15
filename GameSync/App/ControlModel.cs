using System.ComponentModel;
using System.Windows.Input;
using System.Text.Json;

namespace GameSync;

internal record Preferences(string? Monitor = null, bool Regional = false, Area[]? Areas = null, Options? Style = null);
internal sealed class UiCommand(Action run, Func<bool> enabled) : ICommand
{
    public bool CanExecute(object? p) => enabled();
    public void Execute(object? p) => run();
    public event EventHandler? CanExecuteChanged;
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
internal sealed class ControlModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public UiCommand Switch { get; }
    public string Action => Phase is Phase.Starting or Phase.Running or Phase.Stopping ? "עצור" : "התחל";
    public string Status { get; private set; } = "";
    public string Scope { get; private set; } = "";
    public bool Editable => Phase is Phase.Ready or Phase.Fault;
    public Phase Phase { get; private set; }
    public string? Problem { get; private set; }
    public ControlModel(Action toggle) => Switch = new(toggle, () => Phase != Phase.Stopping && (!Editable || Problem == null));
    public void Update(Phase phase, Display? display, bool regional, int count, string? problem, string message = "")
    {
        Phase = phase;
        Problem = problem;
        Scope = (display == null ? "ללא צג" : $"צג {display.Number}   ·   {display.Bounds.Width} × {display.Bounds.Height}") +
            "   ·   " + (regional ? $"{count} אזורים" : "כל המסך");
        Status = message != "" ? message : problem ?? phase switch
        {
            Phase.Starting => "טעינת מנוע הזיהוי…",
            Phase.Running => "תרגום פעיל",
            Phase.Stopping => "עוצר…",
            _ => "מוכן להפעלה"
        };
        PropertyChanged?.Invoke(this, new(null));
        Switch.Refresh();
    }
}
