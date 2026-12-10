using System.Diagnostics;

namespace PDFinium.App.Services;

/// <summary>Printing on macOS and Linux through CUPS: lpstat lists the printers, lp prints the file.</summary>
public static class UnixPrinting
{
    /// <summary>The printers CUPS knows, and its default; empty when CUPS isn't there.</summary>
    public static async Task<(IReadOnlyList<string> Printers, string? Default)> PrintersAsync()
    {
        var listed = await RunAsync("lpstat", ["-a"]);
        var printers = listed == null ? [] : listed.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split(' ', 2)[0].Trim()).Where(n => n.Length > 0).Distinct().ToList();
        var line = await RunAsync("lpstat", ["-d"]);
        var name = line?.Split(':', 2) is [_, var after] ? after.Trim() : null;
        return (printers, printers.Contains(name ?? "") ? name : null);
    }

    /// <summary>Sends a PDF to <paramref name="printer"/>; returns lp's complaint, or null when the job was taken.</summary>
    public static async Task<string?> PrintAsync(string file, string printer, int copies, string pageRanges)
    {
        var args = new List<string> { "-d", printer, "-n", copies.ToString(System.Globalization.CultureInfo.InvariantCulture), "-o", "fit-to-page" };
        if (pageRanges.Length > 0)
        {
            args.AddRange(["-o", "page-ranges=" + pageRanges]);
        }

        args.Add(file);
        var start = new ProcessStartInfo("lp") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        args.ForEach(start.ArgumentList.Add);
        try
        {
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var error = await process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? null : error.Trim().Length > 0 ? error.Trim() : "The printer didn't take the job.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException)
        {
            return "PDFinium couldn't reach the printing system (CUPS).";
        }
    }

    private static async Task<string?> RunAsync(string program, string[] args)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        try
        {
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return output;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
    }
}
