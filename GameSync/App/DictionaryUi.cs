using System.Windows.Data;
using Microsoft.Win32;

namespace GameSync;

public partial class MainWindow
{
    static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5, 10, 5, 5) };
    static ComboBox Choose(params string[] values) => new() { ItemsSource = values, SelectedIndex = 0 };
    bool Ask(string title, UIElement content, string accept = "אישור", double width = 510)
    {
        var dialog = new Window
        {
            Title = title,
            Owner = this,
            Width = width,
            MaxHeight = Math.Min(730, SystemParameters.WorkArea.Height - 40),
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = FontFamily,
            FontSize = 15,
            Background = Background,
            Resources = Resources
        };
        var root = new DockPanel { Margin = new Thickness(18) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        var ok = new Button { Content = accept, MinWidth = 96, Style = (Style)Resources["Action"] };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(new Button { Content = "ביטול", IsCancel = true, MinWidth = 88 });
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = root;
        return dialog.ShowDialog() == true;
    }
    bool Confirm(string message) => MessageBox.Show(this, message, "GameSync", MessageBoxButton.OKCancel,
        MessageBoxImage.Question, MessageBoxResult.Cancel, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == MessageBoxResult.OK;
    void Notice(string message) => MessageBox.Show(this, message, "GameSync", MessageBoxButton.OK, MessageBoxImage.Information,
        MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
    readonly Stack<long> previous = [];
    long cursor, last;
    int request;
    Task? outstanding;
    async void Reload(bool reset = false)
    {
        if (!ready || closing) return;
        int current = ++request;
        if (reset) { cursor = 0; previous.Clear(); }
        var q = Search.Text; var filter = Filter.SelectedIndex; var start = cursor;
        if (outstanding != null) await outstanding;
        if (current != request || closing) return;
        var loading = Task.Run(() => db.Page(start, q, filter, 101));
        outstanding = loading;
        var rows = await loading;
        if (current != request || closing) return;
        var page = rows.Take(100).ToArray();
        last = page.LastOrDefault()?.Cursor ?? 0;
        Table.ItemsSource = page.Select(r => r.Item).ToArray();
        Previous.IsEnabled = previous.Count != 0; Next.IsEnabled = rows.Count > 100;
        PageLabel.Text = $"עמוד {previous.Count + 1}  ·  {page.Length} שורות";
    }
    void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || e.Source != Tabs) return;
        if (Tabs.SelectedIndex == 1) Reload();
        if (Tabs.SelectedIndex == 2) ExamplePaint();
    }
    void FilterChanged(object sender, RoutedEventArgs e) => Reload(true);
    void NextPage(object sender, RoutedEventArgs e) { previous.Push(cursor); cursor = last; Reload(); }
    void PrevPage(object sender, RoutedEventArgs e) { if (previous.TryPop(out var p)) cursor = p; Reload(); }
    Entry[] Selected() => Table.SelectedItems.Cast<Entry>().ToArray();
    void AddWord(object sender, RoutedEventArgs e) => Edit(null);
    void EditWord(object sender, RoutedEventArgs e) { if (Table.SelectedItem is Entry item) Edit(item); }
    void Edit(Entry? item, string? initial = null)
    {
        var src = new TextBox { FlowDirection = FlowDirection.LeftToRight, Text = initial ?? item?.Source ?? "", TextWrapping = TextWrapping.Wrap };
        var he = new TextBox { Text = item?.He ?? "", TextWrapping = TextWrapping.Wrap };
        var whole = new CheckBox { Content = "ביטוי שלם", IsChecked = initial != null || item?.Whole == true };
        var warn = Label("");
        var stack = new StackPanel
        {
            Children ={Label("מקור באנגלית"),src,Label("תרגום לעברית"),he,whole,
            Label("אפשר לאשר תבנית מספרית באמצעות משתנה כמו {amount} בשני השדות."),warn}
        };
        void Validate()
        {
            var other = db.Find(src.Text);
            warn.Text = other != null && other.Id != item?.Id ? "כפילות במילון · " + other.He : "";
        }
        src.TextChanged += (_, _) => Validate(); Validate();
        while (Ask(item == null ? "הוספה למילון" : "עריכת רשומה", stack, "שמירה"))
        {
            try
            {
                db.Save(src.Text, he.Text, whole.IsChecked == true, item);
                Reload(); return;
            }
            catch (ArgumentException ex) { Notice(ex.Message); stack = (StackPanel)Detach(stack); }
        }
    }
    static UIElement Detach(UIElement visual)
    {
        if (LogicalTreeHelper.GetParent(visual) is ContentControl parent) parent.Content = null;
        return visual;
    }
    void DeleteWord(object sender, RoutedEventArgs e)
    {
        var items = Selected();
        if (items.Length == 0 || !Confirm($"למחוק {items.Length} שורות מהמילון?")) return;
        foreach (var item in items) db.Remove(item); Reload();
    }
    void SplitWord(object sender, RoutedEventArgs e)
    {
        if (Table.SelectedItem is not Entry item) return;
        var text = new TextBox { Text = Text.Parts(item.Source).Stem.Replace(", ", " | "), FlowDirection = FlowDirection.LeftToRight, TextWrapping = TextWrapping.Wrap };
        if (!Ask("פיצול", new StackPanel { Children = { Label("הפרידו חלקים באמצעות | במקום הפסיק או הרווח. סדר המילים יישמר."), text } })) return;
        db.Divide(item.Source, text.Text.Split('|', StringSplitOptions.TrimEntries)); Reload();
    }
    void MergeWords(object sender, RoutedEventArgs e)
    {
        var items = Selected();
        if (items.Length < 2) { Notice("סמנו כמה שורות לפי סדר החלקים."); return; }
        var src = string.Join(", ", items.Select(i => i.Source));
        Edit(db.Find(src), src);
    }
    void Undo(object sender, RoutedEventArgs e)
    {
        if (!Confirm("לבטל את הייבוא האחרון? שורות שנערכו מאז יישמרו.")) return;
        Notice($"שורות ששוחזרו · {db.Undo()}"); Reload();
    }
    static DataGrid ListView(bool approval)
    {
        var table = new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Height = 320,
            RowHeight = 36,
            Margin = new Thickness(4),
            IsReadOnly = !approval
        };
        if (approval) table.Columns.Add(new DataGridCheckBoxColumn { Header = "אישור", Binding = new Binding("Approved") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 60 });
        void Add(string title, string key, bool left = false)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(FlowDirectionProperty, left ? FlowDirection.LeftToRight : FlowDirection.RightToLeft));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding(key)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            table.Columns.Add(new DataGridTextColumn
            {
                Header = title,
                Binding = new Binding(key),
                IsReadOnly = true,
                ElementStyle = style,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            });
        }
        Add("מקור", "Source", true);
        if (approval) { Add("תרגום", "He"); Add("בדיקה", "Status"); }
        else Add("הקשר", "Context", true);
        return table;
    }
    void Export(object sender, RoutedEventArgs e)
    {
        var mode = Choose("חסרים ל־ChatGPT", "שורות מסומנות", "השלמת אצווה פתוחה", "גיבוי מלא");
        var open = new ComboBox { ItemsSource = db.OpenBatches(), SelectedIndex = 0, FlowDirection = FlowDirection.LeftToRight };
        var size = new TextBox { Text = "100" };
        var context = new CheckBox { Content = "לכלול הקשר קצר" };
        var copy = new Button { Content = "העתקת הוראות ל־ChatGPT" };
        copy.Click += (_, _) => { Clipboard.SetText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Instructions.txt"))); copy.Content = "ההוראות הועתקו"; };
        var table = ListView(false);
        var summary = Label("");
        Batch? batch = null;
        void Refresh()
        {
            int m = mode.SelectedIndex;
            open.Visibility = m == 2 ? Visibility.Visible : Visibility.Collapsed;
            size.IsEnabled = context.IsEnabled = m < 2;
            table.Visibility = m == 3 ? Visibility.Collapsed : Visibility.Visible;
            batch = m == 3 ? null : m == 2 ? db.Resume(open.SelectedItem as string ?? "") :
                int.TryParse(size.Text, out int n) && n is > 0 and <= 5000 ? db.Prepare(n, context.IsChecked == true, m == 1 ? Selected() : null) : null;
            table.ItemsSource = batch?.Items;
            summary.Text = m == 3 ? "גיבוי מקומי כולל מילון, החלטות פיצול ואצוות. אין לשלוח אותו לתרגום." : $"פריטים לייצוא · {batch?.Items.Length ?? 0}   בדקו את התוכן לפני שיתוף.";
        }
        mode.SelectionChanged += (_, _) => Refresh(); open.SelectionChanged += (_, _) => Refresh();
        size.TextChanged += (_, _) => Refresh(); context.Click += (_, _) => Refresh(); Refresh();
        var panel = new StackPanel { Children = { mode, open, Label("גודל אצווה מרבי · 1 עד 5000"), size, context, summary, table, copy } };
        if (!Ask("ייצוא", panel, "שמירה לקובץ", 770)) return;
        if (mode.SelectedIndex == 3)
        {
            var backup = new SaveFileDialog { Filter = "GameSync|*.gsbackup", FileName = "GameSync.gsbackup" };
            if (backup.ShowDialog(this) == true) db.Backup(backup.FileName);
            return;
        }
        if (batch == null || batch.Items.Length == 0) { Notice("אין פריטים לייצוא בבחירה זו."); return; }
        var file = new SaveFileDialog { Filter = "JSON|*.json", FileName = batch.BatchId + ".json" };
        if (file.ShowDialog(this) == true) File.WriteAllText(file.FileName, db.Export(batch));
    }
    void Import(object sender, RoutedEventArgs e)
    {
        var type = Choose("תשובה לאצווה", "מילון חיצוני · JSON או CSV", "שחזור גיבוי");
        if (!Ask("סוג הייבוא", type, "בחירת קובץ")) return;
        int mode = type.SelectedIndex;
        var file = new OpenFileDialog { Filter = mode switch { 2 => "GameSync|*.gsbackup", 1 => "JSON, CSV|*.json;*.csv", _ => "JSON|*.json" } };
        if (file.ShowDialog(this) != true) return;
        try
        {
            if (mode == 2)
            {
                if (!vm.Editable) { Notice("יש לעצור את הלכידה לפני שחזור."); return; }
                var count = db.Restore(file.FileName, false);
                if (Confirm($"הגיבוי מכיל {count} שורות. להחליף את המילון הנוכחי ואת האצוות?"))
                { db.Backup(settings + ".before-restore.gsbackup"); db.Restore(file.FileName, true); Reload(true); }
                return;
            }
            var text = Lexicon.Load(file.FileName);
            Preview preview;
            if (mode == 1)
            {
                var data = Lexicon.External(text, Path.GetExtension(file.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase));
                var fields = data.SelectMany(d => d.Keys).Distinct().ToArray();
                var src = Choose(fields); var he = Choose(fields); he.SelectedIndex = 1;
                if (!Ask("מיפוי שדות", new StackPanel { Children = { Label("מקור"), src, Label("תרגום"), he } }, "תצוגה מקדימה")) return;
                preview = db.Map(data, (string)src.SelectedItem, (string)he.SelectedItem);
            }
            else preview = db.Inspect(text);
            var grid = ListView(true); grid.ItemsSource = preview.Rows;
            if (!Ask("אישור ייבוא", new StackPanel
            {
                Children ={Label($"שורות בקובץ · {preview.Rows.Count}    חסרות בתשובה · {preview.Remaining}"),
                Label("רק שורות מסומנות ותקינות ייקלטו. שורה שסומנה לבדיקה תישמר לבדיקה בלבד."),grid}
            }, "החלה", 790)) return;
            var applied = db.Apply(preview);
            Reload(true); Notice($"שורות שנקלטו · {applied}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Notice("הייבוא נכשל. יש לבדוק את המבנה, הגרסה והשדות בקובץ."); }
    }
}
