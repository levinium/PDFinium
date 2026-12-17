using System.Text.Json;
using System.Text.Json.Nodes;
using PDFinium.Core.Forms;
using PDFinium.Pdfium;

namespace PDFinium.Core.Text;

/// <summary>
/// Text PDFinium wrote, as it was typed: its words in their looks, how each paragraph is set,
/// the box it wraps in (left, top and width) and its single line spacing. Kept in a mark on the
/// words in the file (other readers pass over it), so the text reopens as it was, not as lines.
/// </summary>
public sealed record TextSource(IReadOnlyList<StyledRun> Runs, IReadOnlyList<ParagraphStyle> Paragraphs, PdfRect Box, double LineFactor)
{
    /// <summary>How its box was sized; text written before sizing was kept wrapped in a set width.</summary>
    public TextSizing Sizing { get; init; } = TextSizing.AutoHeight;

    /// <summary>Where its words sat in a box with a set height.</summary>
    public TextVAlign VAlign { get; init; }

    public string Text => string.Concat(Runs.Select(r => r.Text));

    public string Write()
    {
        var root = new JsonObject
        {
            ["v"] = 1,
            ["box"] = new JsonArray(Box.Left, Box.Bottom, Box.Right, Box.Top),
            ["lf"] = LineFactor,
            ["runs"] = new JsonArray([.. Runs.Select(RunNode)]),
            ["paras"] = new JsonArray([.. Paragraphs.Select(ParaNode)]),
            ["sz"] = (int)Sizing,
        };
        if (VAlign != TextVAlign.Top)
        {
            root["va"] = (int)VAlign;
        }

        return root.ToJsonString();
    }

    public static TextSource? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["v"]?.GetValue<int>() != 1 || root["box"] is not JsonArray box || box.Count != 4
                || root["runs"] is not JsonArray runs)
            {
                return null;
            }

            var parsedRuns = runs.OfType<JsonObject>().Select(r => new StyledRun(
                r["t"]?.GetValue<string>() ?? "",
                new TextStyle(
                    (FieldFont)(r["f"]?.GetValue<int>() ?? 0),
                    r["s"]?.GetValue<double>() ?? 12,
                    r["b"]?.GetValue<bool>() ?? false,
                    r["i"]?.GetValue<bool>() ?? false,
                    r["c"]?.GetValue<uint>() ?? 0)
                {
                    LetterSpacing = r["ls"]?.GetValue<double>() ?? 0,
                    WordSpacing = r["ws"]?.GetValue<double>() ?? 0,
                    Underline = r["u"]?.GetValue<bool>() ?? false,
                    Strike = r["st"]?.GetValue<bool>() ?? false,
                    Script = (TextScript)Math.Clamp(r["sc"]?.GetValue<int>() ?? 0, 0, 2),
                })).ToList();
            if (parsedRuns.Count == 0)
            {
                return null;
            }

            var paras = (root["paras"] as JsonArray)?.OfType<JsonObject>().Select(p => new ParagraphStyle
            {
                Align = (ParagraphAlign)(p["a"]?.GetValue<int>() ?? 0),
                Spacing = p["sp"]?.GetValue<double>(),
                Exactly = p["ex"]?.GetValue<double>(),
                Before = p["bf"]?.GetValue<double>() ?? 0,
                After = p["af"]?.GetValue<double>() ?? 0,
                LeftIndent = p["li"]?.GetValue<double>() ?? 0,
                RightIndent = p["ri"]?.GetValue<double>() ?? 0,
                FirstIndent = p["fi"]?.GetValue<double>() ?? 0,
            }).ToList() ?? [];
            var rect = new PdfRect(box[0]!.GetValue<double>(), box[1]!.GetValue<double>(), box[2]!.GetValue<double>(), box[3]!.GetValue<double>());
            return new TextSource(parsedRuns, paras, rect, root["lf"]?.GetValue<double>() ?? 1.15)
            {
                Sizing = (TextSizing)Math.Clamp(root["sz"]?.GetValue<int>() ?? 1, 0, 3),
                VAlign = (TextVAlign)Math.Clamp(root["va"]?.GetValue<int>() ?? 0, 0, 2),
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static JsonObject RunNode(StyledRun run)
    {
        var node = new JsonObject
        {
            ["t"] = run.Text,
            ["f"] = (int)run.Style.Family,
            ["s"] = Round(run.Style.Size),
            ["b"] = run.Style.Bold,
            ["i"] = run.Style.Italic,
            ["c"] = run.Style.Color,
        };
        if (run.Style.LetterSpacing != 0)
        {
            node["ls"] = Round(run.Style.LetterSpacing);
        }

        if (run.Style.WordSpacing != 0)
        {
            node["ws"] = Round(run.Style.WordSpacing);
        }

        if (run.Style.Underline)
        {
            node["u"] = true;
        }

        if (run.Style.Strike)
        {
            node["st"] = true;
        }

        if (run.Style.Script != TextScript.None)
        {
            node["sc"] = (int)run.Style.Script;
        }

        return node;
    }

    private static JsonObject ParaNode(ParagraphStyle p)
    {
        var node = new JsonObject();
        void Put(string key, double value)
        {
            if (value != 0)
            {
                node[key] = Round(value);
            }
        }

        if (p.Align != ParagraphAlign.Left)
        {
            node["a"] = (int)p.Align;
        }
        if (p.Spacing is { } spacing)
        {
            node["sp"] = Round(spacing);
        }

        if (p.Exactly is { } exactly)
        {
            node["ex"] = Round(exactly);
        }

        Put("bf", p.Before);
        Put("af", p.After);
        Put("li", p.LeftIndent);
        Put("ri", p.RightIndent);
        Put("fi", p.FirstIndent);
        return node;
    }

    private static double Round(double value) => Math.Round(value, 3);
}
