using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PDFinium.Pdfium;

/// <summary>What the Windows print dialog chose: the printer's device context and the pages (copies are the driver's).</summary>
public sealed record WindowsPrintChoice(nint Hdc, IReadOnlyList<int> Pages);

/// <summary>The Windows print dialog, and printers by name.</summary>
[SupportedOSPlatform("windows")]
public static partial class WindowsPrinting
{
    private const uint ReturnDc = 0x100;
    private const uint NoSelection = 0x4;
    private const uint PageNumbers = 0x2;
    private const uint CurrentPage = 0x400000;
    private const uint DriverCopies = 0x40000;

    /// <summary>Shows the print dialog; null when cancelled.</summary>
    public static WindowsPrintChoice? Ask(nint owner, int pageCount, int currentPage)
    {
        var dialog = new PrintDialog
        {
            Size = Marshal.SizeOf<PrintDialog>(),
            Owner = owner,
            Flags = ReturnDc | NoSelection | DriverCopies,
            FromPage = 1,
            ToPage = (ushort)Math.Min(pageCount, ushort.MaxValue),
            MinPage = 1,
            MaxPage = (ushort)Math.Min(pageCount, ushort.MaxValue),
            Copies = 1,
        };
        try
        {
            if (PrintDlgW(ref dialog) == 0 || dialog.Dc == 0)
            {
                return null;
            }

            IReadOnlyList<int> pages = (dialog.Flags & CurrentPage) != 0 ? [Math.Clamp(currentPage, 0, pageCount - 1)]
                : (dialog.Flags & PageNumbers) != 0
                    ? [.. Enumerable.Range(Math.Max(1, (int)dialog.FromPage) - 1, Math.Max(0, Math.Min(pageCount, (int)dialog.ToPage) - Math.Max(1, (int)dialog.FromPage) + 1))]
                    : [.. Enumerable.Range(0, pageCount)];
            return new WindowsPrintChoice(dialog.Dc, pages);
        }
        finally
        {
            if (dialog.DevMode != 0)
            {
                GlobalFree(dialog.DevMode);
            }

            if (dialog.DevNames != 0)
            {
                GlobalFree(dialog.DevNames);
            }
        }
    }

    /// <summary>A device context for the printer called <paramref name="name"/>; 0 when there is none.</summary>
    public static nint PrinterDc(string name) => CreateDCW("WINSPOOL", name, null, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct PrintDialog
    {
        public int Size;
        public nint Owner;
        public nint DevMode;
        public nint DevNames;
        public nint Dc;
        public uint Flags;
        public ushort FromPage;
        public ushort ToPage;
        public ushort MinPage;
        public ushort MaxPage;
        public ushort Copies;
        public nint Instance;
        public nint CustomData;
        public nint PrintHook;
        public nint SetupHook;
        public nint PrintTemplateName;
        public nint SetupTemplateName;
        public nint PrintTemplate;
        public nint SetupTemplate;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "PrintDlgW")]
    private static partial int PrintDlgW(ref PrintDialog dialog);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateDCW(string driver, string device, string? port, nint devMode);
}
