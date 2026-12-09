namespace PDFinium.Pdfium;

/// <summary>One character as PDFium's text layer reads it. Box in user space.</summary>
public readonly record struct PageChar(int CodePoint, PdfRect Box, double FontSize, bool Generated);

/// <summary>A straight piece of a path, in user space.</summary>
public readonly record struct PageLine(double X1, double Y1, double X2, double Y2);

/// <summary>One vector path: its bounds, how it is painted, and its straight segments.</summary>
public sealed record PagePath(PdfRect Bounds, bool Stroke, bool Fill, bool HasCurves, IReadOnlyList<PageLine> Lines);

/// <summary>What is drawn on a page: text, vector paths and image areas, all in user space.</summary>
public sealed record PageContent(IReadOnlyList<PageChar> Chars, IReadOnlyList<PagePath> Paths, IReadOnlyList<PdfRect> Images);
