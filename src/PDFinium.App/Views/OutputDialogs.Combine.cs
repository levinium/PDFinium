using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace PDFinium.App.Views;

public static partial class OutputDialogs
{
    /// <summary>
    /// The PDFs Combine Files joins, in the order they go into the new document: starting from
    /// <paramref name="files"/>, with more added through <paramref name="pickMore"/>. Null if cancelled.
    /// </summary>
    public static async Task<IReadOnlyList<string>?> AskCombineAsync(Window owner, IReadOnlyList<string> files, Func<Task<IReadOnlyList<string>>> pickMore)
    {
        IReadOnlyList<string>? result = null;
        var window = Frame("Combine Files");
        var items = new ObservableCollection<string>(files);
        var list = new ListBox
        {
            Name = "CombineList",
            ItemsSource = items,
            Height = 220,
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((path, _) =>
                new TextBlock { Text = Path.GetFileName(path ?? ""), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis }),
        };
        var up = new Button { Name = "CombineUp", Content = Words(FluentIcons.Common.Icon.ArrowUp, "Move Up") };
        var down = new Button { Name = "CombineDown", Content = Words(FluentIcons.Common.Icon.ArrowDown, "Move Down") };
        var remove = new Button { Name = "CombineRemove", Content = Words(FluentIcons.Common.Icon.Delete, "Remove") };
        var add = new Button { Name = "CombineAdd", Content = Words(FluentIcons.Common.Icon.Add, "Add Files…") };
        var (ok, cancel) = Buttons(FluentIcons.Common.Icon.DocumentMultiple, "Combine");
        ok.Name = "CombineOk";

        void Refresh()
        {
            var at = list.SelectedIndex;
            up.IsEnabled = at > 0;
            down.IsEnabled = at >= 0 && at < items.Count - 1;
            remove.IsEnabled = at >= 0;
            ok.IsEnabled = items.Count >= 2;
        }

        void Move(int by)
        {
            var at = list.SelectedIndex;
            if (at < 0 || at + by < 0 || at + by >= items.Count)
            {
                return;
            }

            items.Move(at, at + by);
            list.SelectedIndex = at + by;
        }

        list.SelectionChanged += (_, _) => Refresh();
        items.CollectionChanged += (_, _) => Refresh();
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        remove.Click += (_, _) =>
        {
            var at = list.SelectedIndex;
            if (at >= 0)
            {
                items.RemoveAt(at);
                list.SelectedIndex = Math.Min(at, items.Count - 1);
            }
        };
        add.Click += async (_, _) =>
        {
            foreach (var path in await pickMore())
            {
                items.Add(path);
            }
        };
        ok.Click += (_, _) =>
        {
            result = [.. items];
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        Refresh();

        var side = new StackPanel { Spacing = 6, Children = { up, down, remove, add } };
        foreach (var b in side.Children.OfType<Button>())
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        grid.Children.Add(list);
        Grid.SetColumn(side, 1);
        grid.Children.Add(side);
        window.Content = Layout("Combine Files",
            Hint("Joins these PDFs, top to bottom, into one new document. The files themselves stay as they are.", 1),
            grid,
            Hint("Pick a file to move or remove it. Save the new document to keep it.", 0.75),
            ButtonRow(ok, cancel));
        await window.ShowDialog(owner);
        return result;
    }
}
