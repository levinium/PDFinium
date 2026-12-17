using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Threading;
using PDFinium.Core;
using PDFinium.Core.Text;

namespace PDFinium.App.Controls;

/// <summary>
/// The editor for words on a PDF page: each letter has a look of its own (font, size, bold,
/// italic, colour, letter and word spacing), and each paragraph is set as Word sets it
/// (alignment, line spacing, space before and after, indents). It lays its words out with
/// <see cref="LayOut"/>, the same layout that puts them on the page, so what is typed looks as
/// it will once typing finishes. Looks are in page points: <see cref="Scale"/> turns them into
/// screen sizes. Enter starts a paragraph, Shift+Enter a line.
/// </summary>
public sealed class RichTextBox : Control, ITypingBox, IEditsText
{
    public static readonly StyledProperty<int> SelectionStartProperty = AvaloniaProperty.Register<RichTextBox, int>(nameof(SelectionStart), coerce: CoerceIndex);

    public static readonly StyledProperty<int> SelectionEndProperty = AvaloniaProperty.Register<RichTextBox, int>(nameof(SelectionEnd), coerce: CoerceIndex);

    public static readonly StyledProperty<IBrush?> CaretBrushProperty = AvaloniaProperty.Register<RichTextBox, IBrush?>(nameof(CaretBrush), Brushes.Black);

    public static readonly StyledProperty<IBrush?> SelectionBrushProperty = AvaloniaProperty.Register<RichTextBox, IBrush?>(nameof(SelectionBrush));

    public static readonly StyledProperty<IBrush?> BorderBrushProperty = AvaloniaProperty.Register<RichTextBox, IBrush?>(nameof(BorderBrush), Brushes.Gray);

    /// <summary>Room round the words inside the border, in screen pixels.</summary>
    public const double Pad = 3;

    private static (string Text, List<StyledRun> Runs)? _copied;

    private readonly List<TextStyle> _looks = [];
    private readonly List<ParagraphStyle> _paragraphs = [];
    private readonly List<Snapshot> _undo = [];
    private readonly List<Snapshot> _redo = [];
    private readonly DispatcherTimer _blink;
    private readonly Client _client;
    private string _text = "";
    private TextStyle? _pending;
    private TypedLayout? _layout;
    private List<(FormattedText Text, Point At)>? _drawn;
    private double? _wantedX;
    private bool _caretShown = true;
    private bool _typing;
    private bool _dragging;

    static RichTextBox()
    {
        FocusableProperty.OverrideDefaultValue<RichTextBox>(true);
        CursorProperty.OverrideDefaultValue<RichTextBox>(new Cursor(StandardCursorType.Ibeam));
        AffectsRender<RichTextBox>(SelectionStartProperty, SelectionEndProperty, CaretBrushProperty, SelectionBrushProperty, BorderBrushProperty);
    }

    public RichTextBox(IReadOnlyList<StyledRun> runs, double scale, IReadOnlyList<ParagraphStyle>? paragraphs = null)
    {
        Scale = scale;
        ClipToBounds = false;
        Base = runs.Count > 0 ? runs[0].Style : new TextStyle(PDFinium.Core.Forms.FieldFont.Helvetica, 12, false, false, 0);
        foreach (var run in runs)
        {
            _looks.AddRange(Enumerable.Repeat(run.Style, run.Text.Length));
        }

        _text = string.Concat(runs.Select(r => r.Text));
        var count = TextBreaks.Paragraphs(_text);
        for (var i = 0; i < count; i++)
        {
            _paragraphs.Add(paragraphs is { Count: > 0 } given ? given[Math.Min(i, given.Count - 1)] : ParagraphStyle.Default);
        }

        _blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blink.Tick += (_, _) =>
        {
            _caretShown = !_caretShown;
            InvalidateVisual();
        };
        _client = new Client(this);
        AddHandler(TextInputMethodClientRequestedEvent, (_, e) => e.Client = _client);
    }

    private static int CoerceIndex(AvaloniaObject o, int value) => Math.Clamp(value, 0, ((RichTextBox)o)._text.Length);

    /// <summary>Screen pixels for a page point.</summary>
    public double Scale { get; }

    /// <summary>The look of an empty box, and of words typed into it.</summary>
    public TextStyle Base { get; private set; }

    /// <summary>
    /// How the words are laid out, from their looks and paragraphs: the layout the page uses,
    /// given by whoever opened the editor. Without one, the words sit on one line.
    /// </summary>
    public Func<IReadOnlyList<StyledRun>, IReadOnlyList<ParagraphStyle>, TypedLayout>? LayOut { get; set; }

    /// <summary>The looks changed: the words may need more or less room.</summary>
    public event EventHandler? LooksChanged;

    /// <summary>Letters were typed, deleted or pasted.</summary>
    public event EventHandler? TextChanged;

    public IBrush? CaretBrush
    {
        get => GetValue(CaretBrushProperty);
        set => SetValue(CaretBrushProperty, value);
    }

    public IBrush? SelectionBrush
    {
        get => GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    public IBrush? BorderBrush
    {
        get => GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    /// <summary>The words: setting them replaces every letter, in the base look.</summary>
    public string? Text
    {
        get => _text;
        set => Replace(0, _text.Length, value ?? "", null, remember: true);
    }

    /// <summary>Where picking started: the end that stays put while Shift moves the other.</summary>
    public int SelectionStart
    {
        get => GetValue(SelectionStartProperty);
        set => SetValue(SelectionStartProperty, value);
    }

    /// <summary>Where the caret is: the end of the pick that moves.</summary>
    public int SelectionEnd
    {
        get => GetValue(SelectionEndProperty);
        set => SetValue(SelectionEndProperty, value);
    }

    /// <summary>The caret, with nothing picked.</summary>
    public int CaretIndex
    {
        get => SelectionEnd;
        set
        {
            var at = Math.Clamp(value, 0, _text.Length);
            SelectionStart = at;
            SelectionEnd = at;
        }
    }

    /// <summary>The words, in runs of one look.</summary>
    public IReadOnlyList<StyledRun> Runs
    {
        get
        {
            if (_text.Length == 0)
            {
                return [new StyledRun("", _pending ?? Base)];
            }

            var runs = new List<StyledRun>();
            var start = 0;
            for (var i = 1; i <= _text.Length; i++)
            {
                if (i == _text.Length || _looks[i] != _looks[start])
                {
                    runs.Add(new StyledRun(_text[start..i], _looks[start]));
                    start = i;
                }
            }

            return runs;
        }
    }

    /// <summary>How each paragraph is set, first to last: one for each paragraph the words have.</summary>
    public IReadOnlyList<ParagraphStyle> Paragraphs => [.. _paragraphs];

    /// <summary>The paragraphs the picked letters (or the caret) are in.</summary>
    public (int First, int Last) ParagraphRange
    {
        get
        {
            var (from, to) = Range;
            return (TextBreaks.ParagraphAt(_text, from), TextBreaks.ParagraphAt(_text, to));
        }
    }

    /// <summary>How the paragraph at the caret (or the first picked one) is set: what the panel shows.</summary>
    public ParagraphStyle ParagraphHere => _paragraphs[Math.Min(ParagraphRange.First, _paragraphs.Count - 1)];

    /// <summary>Whether the words are in more than one look.</summary>
    public bool IsMixed => Runs.Count > 1;

    /// <summary>The look at the caret, or of the first picked letter: what the panel shows.</summary>
    public TextStyle LookHere
    {
        get
        {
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

    /// <summary>The words as laid out now, in page points from the top left of the words.</summary>
    public TypedLayout Layout => _layout ??= Lay();

    /// <summary>Changes how the paragraphs the picked letters (or the caret) are in are set, as Word's Paragraph settings do.</summary>
    public void SetParagraphs(Func<ParagraphStyle, ParagraphStyle> change)
    {
        Remember(merge: false);
        var (first, last) = ParagraphRange;
        for (var i = first; i <= last && i < _paragraphs.Count; i++)
        {
            _paragraphs[i] = change(_paragraphs[i]);
        }

        Changed(looks: true);
    }

    /// <summary>
    /// Changes the look of the picked letters; with none picked, of the word at the caret, or of
    /// what is typed next when the caret is not in a word. With <paramref name="all"/>, of every letter.
    /// </summary>
    public void Restyle(Func<TextStyle, TextStyle> change, bool all = false)
    {
        var (from, to) = all ? (0, _text.Length) : Range;
        if (!all && from == to)
        {
            (from, to) = WordAt(from);
        }

        if (from == to)
        {
            _pending = change(_pending ?? LookHere);
            if (_text.Length == 0 || all)
            {
                Base = _pending;
            }

            Changed(looks: true);
            return;
        }

        Remember(merge: false);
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

        Changed(looks: true);
    }

    /// <summary>Bold (or italic) on, or off when every letter it would touch already has it.</summary>
    public void Toggle(bool bold) => Toggle(bold ? s => s.Bold : s => s.Italic, bold ? (s, on) => s with { Bold = on } : (s, on) => s with { Italic = on });

    /// <summary>
    /// A part of the look on (bold, underline, superscript...) for the picked words, or the word at
    /// the caret, as Word does; off when every letter it would touch already has it.
    /// </summary>
    public void Toggle(Func<TextStyle, bool> has, Func<TextStyle, bool, TextStyle> set)
    {
        var (from, to) = Range;
        if (from == to)
        {
            (from, to) = WordAt(from);
        }

        var on = from == to ? !has(LookHere) : Enumerable.Range(from, to - from).Any(i => !has(_looks[i]));
        Restyle(s => set(s, on));
    }

    public void SelectAll()
    {
        SelectionStart = 0;
        SelectionEnd = _text.Length;
    }

    public Visual Owner => this;

    /// <summary>Undoes the last change typed or made to the looks here; false when there is none, so the document's undo can go on.</summary>
    public bool Undo() => Restore(_undo, _redo);

    public bool Redo() => Restore(_redo, _undo);

    /// <summary>The words were laid out again elsewhere (a new width): lay them out again here.</summary>
    public void Relayout()
    {
        _layout = null;
        _drawn = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    public async void Copy()
    {
        var (from, to) = Range;
        if (to > from && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            var picked = Slice(from, to);
            _copied = (_text[from..to], picked);
            await clipboard.SetTextAsync(Plain(_text[from..to]));
        }
    }

    public void Cut()
    {
        var (from, to) = Range;
        if (to > from)
        {
            Copy();
            Replace(from, to, "", null, remember: true);
        }
    }

    public async void Paste()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || await clipboard.TryGetTextAsync() is not { } pasted)
        {
            return;
        }

        var (from, to) = Range;

        // Words copied from here keep their looks, as Word keeps them.
        if (_copied is { } copied && Plain(copied.Text) == pasted)
        {
            Replace(from, to, copied.Text, copied.Runs, remember: true);
        }
        else
        {
            Replace(from, to, Normalise(pasted), null, remember: true);
        }
    }

    /// <summary>Letters as other programs take them: a line break as a new line.</summary>
    private static string Plain(string text) => text.Replace(TextBreaks.Line, '\n');

    /// <summary>New lines in any form as paragraph ends, and no other control letters.</summary>
    private static string Normalise(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return new string([.. text.Where(c => c == TextBreaks.Paragraph || c == TextBreaks.Line || c == '\t' || !char.IsControl(c))]).Replace('\t', ' ');
    }

    /// <summary>The picked letters in their looks.</summary>
    private List<StyledRun> Slice(int from, int to)
    {
        var runs = new List<StyledRun>();
        for (var i = from; i < to; i++)
        {
            if (runs.Count > 0 && runs[^1].Style == _looks[i])
            {
                runs[^1] = runs[^1] with { Text = runs[^1].Text + _text[i] };
            }
            else
            {
                runs.Add(new StyledRun(_text[i].ToString(), _looks[i]));
            }
        }

        return runs;
    }

    /// <summary>
    /// Puts <paramref name="text"/> in place of the letters from <paramref name="from"/> to
    /// <paramref name="to"/>: in <paramref name="runs"/>' looks when given, else in the look
    /// picked for typing or the look before them. Paragraphs as Word keeps them: deleting a
    /// paragraph's end joins it to the next and takes the next one's settings; each new paragraph
    /// end makes one more with the same settings.
    /// </summary>
    private void Replace(int from, int to, string text, IReadOnlyList<StyledRun>? runs, bool remember, bool merge = false)
    {
        from = Math.Clamp(from, 0, _text.Length);
        to = Math.Clamp(to, from, _text.Length);
        if (from == to && text.Length == 0)
        {
            return;
        }

        if (remember)
        {
            Remember(merge);
        }

        var removed = _text[from..to];
        var at = TextBreaks.ParagraphAt(_text, from);
        var joined = removed.Count(c => c == TextBreaks.Paragraph);
        var split = text.Count(c => c == TextBreaks.Paragraph);
        if ((joined > 0 || split > 0) && _paragraphs.Count > 0)
        {
            var kept = _paragraphs[Math.Min(at + joined, _paragraphs.Count - 1)];
            _paragraphs.RemoveRange(at, Math.Min(joined + 1, _paragraphs.Count - at));
            _paragraphs.InsertRange(at, Enumerable.Repeat(kept, split + 1));
        }

        var look = _pending ?? (to > from ? _looks[from] : from > 0 ? _looks[from - 1] : _looks.Count > 0 ? _looks[0] : Base);
        _looks.RemoveRange(from, to - from);
        if (runs != null)
        {
            _looks.InsertRange(from, runs.SelectMany(r => Enumerable.Repeat(r.Style, r.Text.Length)));
        }
        else
        {
            _looks.InsertRange(from, Enumerable.Repeat(look, text.Length));
        }

        _text = _text[..from] + text + _text[to..];
        if (text.Length > 0)
        {
            _pending = null;
        }

        if (_text.Length > 0)
        {
            Base = _looks[0];
        }

        _typing = true; // The caret moving here is not the user moving it.
        CaretIndex = from + text.Length;
        _typing = false;
        _wantedX = null;
        Changed(looks: false);
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Changed(bool looks)
    {
        Relayout();
        ShowCaret();
        _client.Changed();
        if (looks)
        {
            LooksChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- Undo inside the editor: the words, their looks and the paragraphs, as they were.

    private sealed record Snapshot(string Text, TextStyle[] Looks, ParagraphStyle[] Paragraphs, int Start, int End, bool Typed);

    private Snapshot Now(bool typed = false) => new(_text, [.. _looks], [.. _paragraphs], SelectionStart, SelectionEnd, typed);

    /// <summary>Keeps how things are before a change, for Ctrl+Z; letters typed one after another are one step.</summary>
    private void Remember(bool merge)
    {
        if (!(merge && _undo.Count > 0 && _undo[^1].Typed && _redo.Count == 0 && _lastTyped == SelectionEnd))
        {
            _undo.Add(Now(merge));
            if (_undo.Count > 200)
            {
                _undo.RemoveAt(0);
            }
        }

        _redo.Clear();
    }

    private int _lastTyped = -1;

    private bool Restore(List<Snapshot> from, List<Snapshot> to)
    {
        if (from.Count == 0)
        {
            return false;
        }

        to.Add(Now());
        var back = from[^1];
        from.RemoveAt(from.Count - 1);
        _text = back.Text;
        _looks.Clear();
        _looks.AddRange(back.Looks);
        _paragraphs.Clear();
        _paragraphs.AddRange(back.Paragraphs);
        _pending = null;
        _typing = true;
        SelectionStart = back.Start;
        SelectionEnd = back.End;
        _typing = false;
        _lastTyped = -1;
        Changed(looks: true);
        TextChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // ---- Typing and keys.

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Handled || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        var text = Normalise(e.Text);
        if (text.Length == 0)
        {
            return;
        }

        var (from, to) = Range;
        var merge = from == to && !TextBreaks.HasBreak(text) && text != " ";
        Replace(from, to, text, null, remember: true, merge: merge);
        _lastTyped = merge ? CaretIndex : -1;
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(PlatformKeys.Command);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var word = e.KeyModifiers.HasFlag(PlatformKeys.Word);
        var (from, to) = Range;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.B or Key.I when command && !shift:
                Toggle(e.Key == Key.B);
                break;
            case Key.U when command && !shift:
                Toggle(s => s.Underline, (s, on) => s with { Underline = on });
                break;
            case Key.A when command:
                SelectAll();
                break;
            case Key.C when command:
                Copy();
                break;
            case Key.X when command:
                Cut();
                break;
            case Key.V when command:
                Paste();
                break;
            case Key.Z when command && shift:
            case Key.Y when command:
                Restore(_redo, _undo);
                break;
            case Key.Z when command:
                Restore(_undo, _redo);
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                Replace(from, to, TextBreaks.Paragraph.ToString(), null, remember: true);
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.Shift:
                // Shift+Enter: a new line in the same paragraph, as in Word.
                Replace(from, to, TextBreaks.Line.ToString(), null, remember: true);
                break;
            case Key.Back:
                if (from < to)
                {
                    Replace(from, to, "", null, remember: true);
                }
                else if (from > 0)
                {
                    Replace(word ? WordStart(from) : from - 1, from, "", null, remember: true);
                }

                break;
            case Key.Delete:
                if (from < to)
                {
                    Replace(from, to, "", null, remember: true);
                }
                else if (from < _text.Length)
                {
                    Replace(from, word ? WordEnd(from) : from + 1, "", null, remember: true);
                }

                break;
            case Key.Left:
                MoveTo(!shift && from < to ? from : word ? WordStart(SelectionEnd) : SelectionEnd - 1, shift);
                break;
            case Key.Right:
                MoveTo(!shift && from < to ? to : word ? WordEnd(SelectionEnd) : SelectionEnd + 1, shift);
                break;
            case Key.Up:
            case Key.Down:
                MoveLines(e.Key == Key.Up ? -1 : 1, shift);
                break;
            case Key.Home:
                MoveTo(command ? 0 : Layout.Lines.Count > 0 ? Layout.Lines[LineOf(SelectionEnd)].Start : 0, shift);
                break;
            case Key.End:
                MoveTo(command ? _text.Length : Layout.Lines.Count > 0 ? Layout.Lines[LineOf(SelectionEnd)].End : _text.Length, shift);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    /// <summary>The caret to <paramref name="at"/>; with <paramref name="extend"/>, picking from where picking started.</summary>
    private void MoveTo(int at, bool extend, bool keepColumn = false)
    {
        at = Math.Clamp(at, 0, _text.Length);
        if (!keepColumn)
        {
            _wantedX = null;
        }

        SelectionEnd = at;
        if (!extend)
        {
            SelectionStart = at;
        }

        ShowCaret();
    }

    /// <summary>The caret a line up or down, as near the same place across as the line has.</summary>
    private void MoveLines(int by, bool extend)
    {
        var lines = Layout.Lines;
        if (lines.Count == 0)
        {
            return;
        }

        var line = LineOf(SelectionEnd);
        _wantedX ??= CaretX(SelectionEnd);
        var target = line + by;
        if (target < 0)
        {
            MoveTo(0, extend);
            return;
        }

        if (target >= lines.Count)
        {
            MoveTo(_text.Length, extend);
            return;
        }

        MoveTo(Nearest(lines[target], _wantedX.Value), extend, keepColumn: true);
    }

    private int WordStart(int at)
    {
        while (at > 0 && !char.IsLetterOrDigit(_text[at - 1]))
        {
            at--;
        }

        while (at > 0 && char.IsLetterOrDigit(_text[at - 1]))
        {
            at--;
        }

        return at;
    }

    private int WordEnd(int at)
    {
        while (at < _text.Length && !char.IsLetterOrDigit(_text[at]))
        {
            at++;
        }

        while (at < _text.Length && char.IsLetterOrDigit(_text[at]))
        {
            at++;
        }

        return at;
    }

    private (int, int) WordAt(int at)
    {
        var (from, to) = (at, at);
        while (from > 0 && char.IsLetterOrDigit(_text[from - 1]))
        {
            from--;
        }

        while (to < _text.Length && char.IsLetterOrDigit(_text[to]))
        {
            to++;
        }

        return (from, to);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectionStartProperty || change.Property == SelectionEndProperty)
        {
            if (!_typing && IsFocused)
            {
                _pending = null; // Moving the caret forgets a look picked for typing.
            }

            _client.Changed();
        }
    }

    // ---- The pointer: click to put the caret, drag to pick, double-click a word, triple-click a paragraph.

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            // A right click keeps the pick, for the menu to act on.
            Focus();
            return;
        }

        Focus();
        var at = PositionAt(point.Position);
        if (e.ClickCount == 2)
        {
            var (from, to) = WordAt(at);
            SelectionStart = from;
            SelectionEnd = to;
        }
        else if (e.ClickCount >= 3)
        {
            var start = _text.LastIndexOf(TextBreaks.Paragraph, Math.Max(0, at - 1)) + 1;
            if (at == 0)
            {
                start = 0;
            }

            var end = _text.IndexOf(TextBreaks.Paragraph, at);
            SelectionStart = start;
            SelectionEnd = end < 0 ? _text.Length : end;
        }
        else
        {
            MoveTo(at, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            _dragging = true;
            e.Pointer.Capture(this);
        }

        ShowCaret();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            MoveTo(PositionAt(e.GetPosition(this)), extend: true);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging)
        {
            _dragging = false;
            e.Pointer.Capture(null);
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        ShowCaret();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _blink.Stop();
        InvalidateVisual();
    }

    private void ShowCaret()
    {
        _caretShown = true;
        _blink.Stop();
        if (IsFocused)
        {
            _blink.Start();
        }

        InvalidateVisual();
    }

    // ---- Where things are: page points from the words' top left, and this control's pixels.

    private TypedLayout Lay()
    {
        var runs = Runs;
        if (LayOut != null)
        {
            return LayOut(runs, _paragraphs);
        }

        // Without the page's layout: one line, measured with the standard fonts' widths.
        var look = runs[0].Style;
        var carets = new List<double> { 0 };
        var x = 0.0;
        for (var i = 0; i < _text.Length; i++)
        {
            x += PDFinium.Core.Forms.FontMetrics.Measure(_looks[i].Family, _looks[i].Bold, _looks[i].Italic, _text[i].ToString(), _looks[i].Size);
            carets.Add(x);
        }

        var pieces = runs.Where(r => r.Text.Length > 0).Select(r => new LaidPiece(r.Text, r.Style, 0, 0)).ToList();
        var line = new TypedLine(0, _text.Length, pieces, carets, look.Size * 0.8, look.Size * 0.8, look.Size * 0.2);
        return new TypedLayout([line], x, look.Size);
    }

    /// <summary>The line the caret at <paramref name="at"/> is on.</summary>
    private int LineOf(int at)
    {
        var lines = Layout.Lines;
        for (var i = 0; i < lines.Count; i++)
        {
            if (at <= lines[i].End)
            {
                return at >= lines[i].Start || i == 0 ? i : i - 1;
            }
        }

        return Math.Max(0, lines.Count - 1);
    }

    /// <summary>Where across the caret at <paramref name="at"/> is, in page points.</summary>
    private double CaretX(int at)
    {
        if (Layout.Lines.Count == 0)
        {
            return 0;
        }

        var line = Layout.Lines[LineOf(at)];
        return line.Carets[Math.Clamp(at - line.Start, 0, line.Carets.Count - 1)];
    }

    /// <summary>The place in a line nearest <paramref name="x"/> page points across.</summary>
    private static int Nearest(TypedLine line, double x)
    {
        var best = 0;
        for (var k = 1; k < line.Carets.Count; k++)
        {
            if (Math.Abs(line.Carets[k] - x) < Math.Abs(line.Carets[best] - x))
            {
                best = k;
            }
        }

        return line.Start + best;
    }

    /// <summary>The place in the words nearest a point of this control.</summary>
    public int PositionAt(Point local)
    {
        var lines = Layout.Lines;
        if (lines.Count == 0)
        {
            return 0;
        }

        var x = (local.X - Pad) / Scale;
        var y = (local.Y - Pad) / Scale;
        var line = lines[^1];
        for (var i = 0; i < lines.Count; i++)
        {
            // Down to halfway to the next line.
            var below = i + 1 < lines.Count ? (lines[i].Bottom + lines[i + 1].Top) / 2 : double.PositiveInfinity;
            if (y < below)
            {
                line = lines[i];
                break;
            }
        }

        return Nearest(line, x);
    }

    /// <summary>The letters from <paramref name="from"/> to <paramref name="to"/>, one rectangle per line, in this control's coordinates.</summary>
    public IEnumerable<Rect> RangeRects(int from, int to)
    {
        var s = Scale;
        foreach (var line in Layout.Lines)
        {
            var a = Math.Max(from, line.Start);
            var b = Math.Min(to, line.End);
            var past = to > line.End && from <= line.End && line.End < _text.Length && TextBreaks.IsBreak(_text[line.End]);
            if (a > b || (a == b && !past))
            {
                continue;
            }

            var left = line.Carets[a - line.Start];
            var right = line.Carets[b - line.Start] + (past ? line.Ascent * 0.3 : 0); // A picked break shows as a little room after the line.
            yield return new Rect(Pad + left * s, Pad + line.Top * s, Math.Max(1, (right - left) * s), (line.Ascent + line.Descent) * s);
        }
    }

    /// <summary>Where the caret is drawn, in this control's coordinates.</summary>
    public Rect CaretRect
    {
        get
        {
            var lines = Layout.Lines;
            if (lines.Count == 0)
            {
                return new Rect(Pad, Pad, 1, Base.Size * Scale);
            }

            var line = lines[LineOf(SelectionEnd)];
            var size = (_pending ?? LookHere).Size;
            var ascent = Math.Max(line.Ascent, size * 0.75);
            var x = Pad + CaretX(SelectionEnd) * Scale;
            return new Rect(x, Pad + (line.Baseline - ascent) * Scale, Math.Max(1, Scale * 0.08), (ascent + Math.Max(line.Descent, size * 0.2)) * Scale);
        }
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new((Layout.Width * Scale) + (2 * Pad) + 2, (Layout.Height * Scale) + (2 * Pad));

    // ---- Drawing: the words where the page will have them, piece by piece in their looks.

    public override void Render(DrawingContext context)
    {
        // See-through: the canvas whites out the words being replaced and draws the box's outline and grips around these.
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, bounds);
        if (BorderBrush is { } border)
        {
            context.DrawRectangle(new Pen(border, 1), bounds.Deflate(0.5));
        }

        var (from, to) = Range;
        if (to > from && SelectionBrush is { } picked)
        {
            foreach (var r in RangeRects(from, to))
            {
                context.FillRectangle(picked, r);
            }
        }

        foreach (var (text, at) in _drawn ??= Pieces())
        {
            context.DrawText(text, at);
        }

        foreach (var (brush, bar) in _bars)
        {
            context.FillRectangle(brush, bar);
        }

        if (IsFocused && from == to && _caretShown && CaretBrush is { } caret)
        {
            context.FillRectangle(caret, CaretRect);
        }
    }

    /// <summary>Underlines and strikethroughs, drawn over the words.</summary>
    private List<(IBrush Brush, Rect Bar)> _bars = [];

    /// <summary>
    /// The words to draw: each piece in its look (superscript and subscript smaller, raised or
    /// lowered); spaced ones letter by letter or word by word, where the layout puts them. Their
    /// underlines and strikethroughs go in <see cref="_bars"/>, under spaces but not past a line's last word.
    /// </summary>
    private List<(FormattedText, Point)> Pieces()
    {
        var drawn = new List<(FormattedText, Point)>();
        _bars = [];
        var s = Scale;
        foreach (var line in Layout.Lines)
        {
            for (var n = 0; n < line.Pieces.Count; n++)
            {
                var piece = line.Pieces[n];
                var look = piece.Style;
                var typeface = new Typeface(PageCanvas.FontFamilyFor(look.Family), look.Italic ? FontStyle.Italic : FontStyle.Normal, look.Bold ? FontWeight.Bold : FontWeight.Normal);
                var brush = BrushOf(look.Color);
                FormattedText Text(string words) => new(words, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, Math.Max(1, look.DrawnSize * s), brush);
                var baseline = Pad + (line.Baseline - look.Rise) * s;
                var reach = n == line.Pieces.Count - 1 ? piece.Text.TrimEnd().Length : piece.Text.Length;
                var (x0, x1) = (line.Carets[piece.Start - line.Start], line.Carets[piece.Start + reach - line.Start]);
                foreach (var (rise, thickness) in look.Lines())
                {
                    var middle = baseline - rise * s;
                    var tall = Math.Max(1, thickness * s);
                    if (x1 > x0)
                    {
                        _bars.Add((brush, new Rect(Pad + x0 * s, middle - tall / 2, (x1 - x0) * s, tall)));
                    }
                }

                var spaced = look.LetterSpacing != 0 || look.WordSpacing + piece.Spread != 0;
                if (!spaced)
                {
                    var whole = Text(piece.Text);
                    drawn.Add((whole, new Point(Pad + line.Carets[piece.Start - line.Start] * s, baseline - whole.Baseline)));
                    continue;
                }

                var k = 0;
                while (k < piece.Text.Length)
                {
                    var end = k + 1;
                    if (look.LetterSpacing == 0)
                    {
                        // Word by word: a word and the spaces after it.
                        while (end < piece.Text.Length && piece.Text[end] != ' ' && piece.Text[end - 1] != ' ')
                        {
                            end++;
                        }
                    }

                    var part = Text(piece.Text[k..end]);
                    drawn.Add((part, new Point(Pad + line.Carets[piece.Start + k - line.Start] * s, baseline - part.Baseline)));
                    k = end;
                }
            }
        }

        return drawn;
    }

    internal static IBrush BrushOf(uint rgb) => new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    /// <summary>
    /// What an input method (accented and Asian letters) needs: where the caret is, so its window
    /// opens there, and the words round it. What it makes arrives as typing.
    /// </summary>
    private sealed class Client(RichTextBox box) : TextInputMethodClient
    {
        public override Visual TextViewVisual => box;

        public override bool SupportsPreedit => false;

        public override bool SupportsSurroundingText => true;

        public override string SurroundingText => box._text;

        public override Rect CursorRectangle => box.CaretRect;

        public override TextSelection Selection
        {
            get => new(box.SelectionStart, box.SelectionEnd);
            set
            {
                box.SelectionStart = value.Start;
                box.SelectionEnd = value.End;
            }
        }

        public void Changed()
        {
            RaiseCursorRectangleChanged();
            RaiseSurroundingTextChanged();
            RaiseSelectionChanged();
        }
    }
}

/// <summary>Editing words with the keyboard shortcuts and the Edit menu: what they do in the box being typed in.</summary>
public interface IEditsText
{
    Visual Owner { get; }

    void Cut();

    void Copy();

    void Paste();

    void SelectAll();

    /// <summary>Undoes typing here; false when there is nothing to undo here.</summary>
    bool Undo();

    bool Redo();
}

/// <summary>An edit box on the page, rich (<see cref="RichTextBox"/>) or plain: what the canvas needs of either.</summary>
public interface ITypingBox
{
    string? Text { get; }

    int SelectionStart { get; set; }

    int SelectionEnd { get; set; }

    int CaretIndex { get; set; }

    bool IsFocused { get; }

    void Copy();

    void Cut();

    void Paste();

    /// <summary>The letters from <paramref name="from"/> to <paramref name="to"/>, one rectangle per line, in the box's coordinates.</summary>
    IEnumerable<Rect> RangeRects(int from, int to);

    /// <summary>The place in the words nearest a point of the box.</summary>
    int PositionAt(Point local);
}

/// <summary>A plain text box on the page (a text box comment being typed).</summary>
public sealed class PlainTypingBox : TextBox, ITypingBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    private Avalonia.Controls.Presenters.TextPresenter? Presenter =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(this).OfType<Avalonia.Controls.Presenters.TextPresenter>().FirstOrDefault();

    public IEnumerable<Rect> RangeRects(int from, int to)
    {
        if (to <= from || Presenter is not { } presenter || presenter.TransformToVisual(this) is not { } toBox)
        {
            yield break;
        }

        foreach (var r in presenter.TextLayout.HitTestTextRange(from, to - from))
        {
            yield return r.TransformToAABB(toBox);
        }
    }

    public int PositionAt(Point local)
    {
        UpdateLayout();
        if (Presenter is not { } presenter || this.TranslatePoint(local, presenter) is not { } inside)
        {
            return CaretIndex;
        }

        var hit = presenter.TextLayout.HitTestPoint(inside);
        return Math.Clamp(hit.TextPosition + (hit.IsTrailing ? 1 : 0), 0, Text?.Length ?? 0);
    }

    void ITypingBox.Copy() => Copy();

    void ITypingBox.Cut() => Cut();

    void ITypingBox.Paste() => Paste();
}
