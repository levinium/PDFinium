using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFinium.Core.Text;

namespace PDFinium.App.ViewModels;

/// <summary>A choice of line spacing, as Word lists them: a multiple of single spacing, or an exact distance.</summary>
public sealed record LineSpacingChoice(string Label, double Multiple, bool Exact = false)
{
    public override string ToString() => Label;
}

/// <summary>
/// The panel's character spacing and paragraph settings for text, as Word's Font (Advanced) and
/// Paragraph settings have them: letter and word spacing for the picked letters, and alignment,
/// line spacing, space before and after and indents for the paragraphs they are in.
/// </summary>
public sealed partial class TextLayoutSettings(
    Func<TextStyle> look,
    Action<Func<TextStyle, TextStyle>, string, string?> restyle,
    Func<ParagraphStyle> paragraph,
    Action<Func<ParagraphStyle, ParagraphStyle>, string, string?> setParagraph) : ObservableObject
{
    public static IReadOnlyList<LineSpacingChoice> SpacingChoices { get; } =
    [
        new("Single", 1),
        new("1.15", 1.15),
        new("1.5 Lines", 1.5),
        new("Double", 2),
        new("Triple", 3),
        new("Exactly", 0, Exact: true),
    ];

    private ParagraphStyle Paragraph => paragraph();

    public double LetterSpacing
    {
        get => Math.Round(look().LetterSpacing, 2);
        set => Spacing(value, LetterSpacing, s => s with { LetterSpacing = value }, "Letter spacing", "letters");
    }

    public double WordSpacing
    {
        get => Math.Round(look().WordSpacing, 2);
        set => Spacing(value, WordSpacing, s => s with { WordSpacing = value }, "Word spacing", "words");
    }

    public bool Underline
    {
        get => look().Underline;
        set => Switch(value, Underline, s => s with { Underline = value }, value ? "Underline" : "No underline");
    }

    public bool Strike
    {
        get => look().Strike;
        set => Switch(value, Strike, s => s with { Strike = value }, value ? "Strikethrough" : "No strikethrough");
    }

    /// <summary>Superscript: raised and smaller. On takes subscript off, as in Word.</summary>
    public bool Superscript
    {
        get => look().Script == TextScript.Super;
        set => Switch(value, Superscript, s => s with { Script = value ? TextScript.Super : TextScript.None }, value ? "Superscript" : "No superscript");
    }

    /// <summary>Subscript: lowered and smaller. On takes superscript off.</summary>
    public bool Subscript
    {
        get => look().Script == TextScript.Sub;
        set => Switch(value, Subscript, s => s with { Script = value ? TextScript.Sub : TextScript.None }, value ? "Subscript" : "No subscript");
    }

    private void Switch(bool value, bool now, Func<TextStyle, TextStyle> change, string description)
    {
        if (value != now)
        {
            restyle(change, description, null);
        }

        Refresh();
    }

    private void Spacing(double value, double now, Func<TextStyle, TextStyle> change, string description, string merge)
    {
        if (value >= -20 && value <= 200 && Math.Abs(value - now) > 0.001)
        {
            restyle(change, description, merge);
            Refresh();
        }
    }

    public bool IsLeft => Paragraph.Align == ParagraphAlign.Left;

    public bool IsCenter => Paragraph.Align == ParagraphAlign.Center;

    public bool IsRight => Paragraph.Align == ParagraphAlign.Right;

    public bool IsJustify => Paragraph.Align == ParagraphAlign.Justify;

    /// <summary>Lines left, centred, right or justified; the current one's button shows pressed.</summary>
    [RelayCommand]
    private void Align(string align)
    {
        var value = Enum.Parse<ParagraphAlign>(align);
        if (value != Paragraph.Align)
        {
            Set(p => p with { Align = value }, value switch
            {
                ParagraphAlign.Center => "Centre",
                ParagraphAlign.Right => "Align right",
                ParagraphAlign.Justify => "Justify",
                _ => "Align left",
            });
        }
        else
        {
            Refresh(); // Clicking the pressed button leaves it pressed.
        }
    }

    public LineSpacingChoice LineSpacing
    {
        get => Paragraph.Exactly != null
            ? SpacingChoices[^1]
            : SpacingChoices.FirstOrDefault(c => !c.Exact && Math.Abs(c.Multiple - (Paragraph.Spacing ?? 1)) < 0.001)
              ?? new LineSpacingChoice($"{Paragraph.Spacing:0.##} Lines", Paragraph.Spacing ?? 1);
        set
        {
            if (value == null || value == LineSpacing)
            {
                return;
            }

            if (value.Exact)
            {
                Set(p => p with { Exactly = p.Exactly ?? Math.Round(look().Size * 1.15 * (p.Spacing ?? 1), 1) }, "Line spacing");
            }
            else
            {
                Set(p => p with { Exactly = null, Spacing = Math.Abs(value.Multiple - 1) < 0.001 ? null : value.Multiple }, "Line spacing");
            }
        }
    }

    /// <summary>Exactly: the distance between baselines, in points.</summary>
    public bool IsExact => Paragraph.Exactly != null;

    public double ExactSpacing
    {
        get => Math.Round(Paragraph.Exactly ?? look().Size * 1.15, 1);
        set
        {
            if (value >= 1 && value <= 400 && Math.Abs(value - ExactSpacing) > 0.01)
            {
                Set(p => p with { Exactly = value }, "Line spacing", "exactly");
            }
        }
    }

    public double Before
    {
        get => Paragraph.Before;
        set => Points(value, Before, p => p with { Before = value }, "Space before", "before", 0);
    }

    public double After
    {
        get => Paragraph.After;
        set => Points(value, After, p => p with { After = value }, "Space after", "after", 0);
    }

    public double LeftIndent
    {
        get => Paragraph.LeftIndent;
        set => Points(value, LeftIndent, p => p with { LeftIndent = value }, "Indent", "left", 0);
    }

    public double RightIndent
    {
        get => Paragraph.RightIndent;
        set => Points(value, RightIndent, p => p with { RightIndent = value }, "Indent", "right", 0);
    }

    /// <summary>The first line's indent beyond the left one; negative hangs it out to the left.</summary>
    public double FirstIndent
    {
        get => Paragraph.FirstIndent;
        set => Points(value, FirstIndent, p => p with { FirstIndent = value }, "First line indent", "first", -400);
    }

    private void Points(double value, double now, Func<ParagraphStyle, ParagraphStyle> change, string description, string merge, double least)
    {
        if (value >= least && value <= 400 && Math.Abs(value - now) > 0.001)
        {
            Set(change, description, merge);
        }
    }

    private void Set(Func<ParagraphStyle, ParagraphStyle> change, string description, string? merge = null)
    {
        setParagraph(change, description, merge);
        Refresh();
    }

    public void Refresh() => OnPropertyChanged(string.Empty);
}
