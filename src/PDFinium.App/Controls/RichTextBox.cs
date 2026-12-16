using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using PDFinium.Core.Text;

namespace PDFinium.App.Controls;

/// <summary>
/// A text box whose letters each have a look of their own (font, size, bold, italic, colour), as
/// words on a PDF page do. Typing, the caret, picking, the clipboard and input methods are the
/// plain text box's; only the drawing knows the looks. Looks are in page points: <see cref="Scale"/>
/// turns them into screen sizes.
/// </summary>
public sealed class RichTextBox : TextBox
{
    private readonly List<TextStyle> _looks = [];
    private string _known = "";
    private TextStyle? _pending;
    private RichPresenter? _presenter;

    public RichTextBox(IReadOnlyList<StyledRun> runs, double scale)
    {
        Scale = scale;
        Template = RichTemplate;
        ClearSelectionOnLostFocus = false; // The picked words stay picked, and shown, while a look is chosen for them.
        Base = runs.Count > 0 ? runs[0].Style : new TextStyle(PDFinium.Core.Forms.FieldFont.Helvetica, 12, false, false, 0);
        foreach (var run in runs)
        {
            _looks.AddRange(Enumerable.Repeat(run.Style, run.Text.Length));
        }

        _known = string.Concat(runs.Select(r => r.Text));
        Text = _known;
        ApplyBase();
    }

    protected override Type StyleKeyOverride => typeof(TextBox);

    /// <summary>Screen pixels for a page point.</summary>
    public double Scale { get; }

    /// <summary>The look of an empty box, and of words typed into it.</summary>
    public TextStyle Base { get; private set; }

    /// <summary>The looks changed: the words may need more or less room.</summary>
    public event EventHandler? LooksChanged;

    /// <summary>The words, in runs of one look.</summary>
    public IReadOnlyList<StyledRun> Runs
    {
        get
        {
            var text = Text ?? "";
            Sync(text);
            if (text.Length == 0)
            {
                return [new StyledRun("", _pending ?? Base)];
            }

            var runs = new List<StyledRun>();
            var start = 0;
            for (var i = 1; i <= text.Length; i++)
            {
                if (i == text.Length || _looks[i] != _looks[start])
                {
                    runs.Add(new StyledRun(text[start..i], _looks[start]));
                    start = i;
                }
            }

            return runs;
        }
    }

    /// <summary>Whether the words are in more than one look.</summary>
    public bool IsMixed => Runs.Count > 1;

    /// <summary>The look at the caret, or of the first picked letter: what the panel shows.</summary>
    public TextStyle LookHere
    {
        get
        {
            Sync(Text ?? "");
            var (from, to) = Range;
            if (_pending is { } pending && from == to)
            {
                return pending;
            }

            var at = from < to ? from : from - 1;
            return at >= 0 && at < _looks.Count ? _looks[at] : _looks.Count > 0 ? _looks[0] : Base;
        }
    }

    /// <summary>The picked letters, start before end; kept while the focus is elsewhere (the Properties panel, the bar).</summary>
    public (int From, int To) Range => (Math.Min(SelectionStart, SelectionEnd), Math.Max(SelectionStart, SelectionEnd));

    /// <summary>
    /// Changes the look of the picked letters; with none picked, of the word at the caret, or of
    /// what is typed next when the caret is not in a word. With <paramref name="all"/>, of every letter.
    /// </summary>
    public void Restyle(Func<TextStyle, TextStyle> change, bool all = false)
    {
        var text = Text ?? "";
        Sync(text);
        var (from, to) = all ? (0, text.Length) : Range;
        if (!all && from == to)
        {
            (from, to) = WordAt(text, from);
        }

        if (from == to)
        {
            _pending = change(_pending ?? LookHere);
            if (text.Length == 0 || all)
            {
                Base = _pending;
                ApplyBase();
            }

            return;
        }

        for (var i = from; i < to; i++)
        {
            _looks[i] = change(_looks[i]);
        }

        if (all)
        {
            Base = change(Base);
        }

        if (from == 0)
        {
            Base = _looks[0];
        }

        ApplyBase();
        Redraw();
    }

    /// <summary>Bold (or italic) on, or off when every letter it would touch already has it.</summary>
    public void Toggle(bool bold)
    {
        var text = Text ?? "";
        Sync(text);
        var (from, to) = Range;
        if (from == to)
        {
            (from, to) = WordAt(text, from);
        }

        var on = from == to
            ? !(bold ? LookHere.Bold : LookHere.Italic)
            : Enumerable.Range(from, to - from).Any(i => !(bold ? _looks[i].Bold : _looks[i].Italic));
        Restyle(s => bold ? s with { Bold = on } : s with { Italic = on });
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == PlatformKeys.Command && e.Key is Key.B or Key.I)
        {
            Toggle(e.Key == Key.B);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            Sync(Text ?? "");
            Redraw();
        }
        else if ((change.Property == SelectionStartProperty || change.Property == SelectionEndProperty) && IsFocused && _known == (Text ?? ""))
        {
            _pending = null; // Moving the caret forgets a look picked for typing.
        }
    }

    /// <summary>Brings the looks in step with words typed, deleted or pasted: new letters take the look before them.</summary>
    private void Sync(string text)
    {
        if (text == _known)
        {
            return;
        }

        var old = _known;
        var prefix = 0;
        while (prefix < old.Length && prefix < text.Length && old[prefix] == text[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < old.Length - prefix && suffix < text.Length - prefix && old[^(suffix + 1)] == text[^(suffix + 1)])
        {
            suffix++;
        }

        var removed = old.Length - prefix - suffix;
        var added = text.Length - prefix - suffix;
        var look = _pending ?? (removed > 0 ? _looks[prefix] : prefix > 0 ? _looks[prefix - 1] : _looks.Count > 0 ? _looks[0] : Base);
        _looks.RemoveRange(prefix, removed);
        _looks.InsertRange(prefix, Enumerable.Repeat(look, added));
        _known = text;
        if (added > 0)
        {
            _pending = null;
        }
    }

    private static (int, int) WordAt(string text, int at)
    {
        var (from, to) = (at, at);
        while (from > 0 && char.IsLetterOrDigit(text[from - 1]))
        {
            from--;
        }

        while (to < text.Length && char.IsLetterOrDigit(text[to]))
        {
            to++;
        }

        return (from, to);
    }

    /// <summary>The box's own look (the caret's height in an empty box, and the first letter's) is the base look.</summary>
    private void ApplyBase()
    {
        var look = _looks.Count > 0 ? _looks[0] : Base;
        FontFamily = PageCanvas.FontFamilyFor(look.Family);
        FontWeight = look.Bold ? FontWeight.Bold : FontWeight.Normal;
        FontStyle = look.Italic ? FontStyle.Italic : FontStyle.Normal;
        FontSize = Math.Max(4, look.Size * Scale);
        Foreground = BrushOf(look.Color);
    }

    private void Redraw()
    {
        _presenter?.Refresh();
        LooksChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static IBrush BrushOf(uint rgb) => new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    /// <summary>The letters' looks for drawing, as spans of the words; null when there is only one.</summary>
    private List<ValueSpan<TextRunProperties>>? Overrides(string text)
    {
        if (text != _known || _looks.Count != text.Length || _looks.All(l => l == _looks[0]))
        {
            return null;
        }

        var spans = new List<ValueSpan<TextRunProperties>>();
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i == text.Length || _looks[i] != _looks[start])
            {
                var look = _looks[start];
                var typeface = new Typeface(PageCanvas.FontFamilyFor(look.Family), look.Italic ? FontStyle.Italic : FontStyle.Normal, look.Bold ? FontWeight.Bold : FontWeight.Normal);
                spans.Add(new ValueSpan<TextRunProperties>(start, i - start, new GenericTextRunProperties(typeface, Math.Max(4, look.Size * Scale), foregroundBrush: BrushOf(look.Color))));
                start = i;
            }
        }

        return spans;
    }

    /// <summary>The text box's parts, with a presenter that draws each letter in its look.</summary>
    private static readonly FuncControlTemplate<RichTextBox> RichTemplate = new((box, scope) =>
    {
        var presenter = new RichPresenter(box) { Name = "PART_TextPresenter" };
        presenter.Bind(TextPresenter.TextProperty, box.GetObservable(TextProperty));
        presenter.Bind(TextPresenter.CaretIndexProperty, box.GetObservable(CaretIndexProperty));
        presenter.Bind(TextPresenter.SelectionStartProperty, box.GetObservable(SelectionStartProperty));
        presenter.Bind(TextPresenter.SelectionEndProperty, box.GetObservable(SelectionEndProperty));
        presenter.Bind(TextPresenter.TextAlignmentProperty, box.GetObservable(TextAlignmentProperty));
        presenter.Bind(TextPresenter.TextWrappingProperty, box.GetObservable(TextWrappingProperty));
        presenter.Bind(TextPresenter.LineHeightProperty, box.GetObservable(LineHeightProperty));
        presenter.Bind(TextPresenter.LetterSpacingProperty, box.GetObservable(LetterSpacingProperty));
        presenter.Bind(TextPresenter.SelectionBrushProperty, box.GetObservable(SelectionBrushProperty));
        presenter.Bind(TextPresenter.SelectionForegroundBrushProperty, box.GetObservable(SelectionForegroundBrushProperty));
        presenter.Bind(TextPresenter.CaretBrushProperty, box.GetObservable(CaretBrushProperty));
        presenter.Bind(TextPresenter.CaretBlinkIntervalProperty, box.GetObservable(CaretBlinkIntervalProperty));
        presenter.Bind(Layoutable.HorizontalAlignmentProperty, box.GetObservable(HorizontalContentAlignmentProperty));
        presenter.Bind(Layoutable.VerticalAlignmentProperty, box.GetObservable(VerticalContentAlignmentProperty));
        var scroll = new ScrollViewer
        {
            Name = "PART_ScrollViewer",
            Content = presenter,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        var border = new Border { Name = "PART_BorderElement", Child = scroll };
        border.Bind(Border.BackgroundProperty, box.GetObservable(BackgroundProperty));
        border.Bind(Border.BorderBrushProperty, box.GetObservable(BorderBrushProperty));
        border.Bind(Border.BorderThicknessProperty, box.GetObservable(BorderThicknessProperty));
        border.Bind(Border.CornerRadiusProperty, box.GetObservable(CornerRadiusProperty));
        border.Bind(Decorator.PaddingProperty, box.GetObservable(PaddingProperty));
        scope.Register(presenter.Name, presenter);
        scope.Register(scroll.Name, scroll);
        scope.Register(border.Name, border);
        box._presenter = presenter;
        return border;
    });

    /// <summary>Draws the box's words with each letter in its look.</summary>
    private sealed class RichPresenter(RichTextBox box) : TextPresenter
    {
        private static readonly FieldInfo? Constraint = typeof(TextPresenter).GetField("_constraint", BindingFlags.Instance | BindingFlags.NonPublic);

        public void Refresh()
        {
            InvalidateTextLayout();
            InvalidateMeasure();
        }

        protected override TextLayout CreateTextLayout()
        {
            var text = Text ?? "";
            if (!string.IsNullOrEmpty(PreeditText) || Constraint?.GetValue(this) is not Size room || box.Overrides(text) is not { } spans)
            {
                return base.CreateTextLayout();
            }

            var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
            return new TextLayout(text, typeface, FontSize, Foreground, TextAlignment, TextWrapping, TextTrimming.None, null, FlowDirection,
                room.Width, room.Height, LineHeight, LetterSpacing, 0, FontFeatures, spans);
        }
    }
}
