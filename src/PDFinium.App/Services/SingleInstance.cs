using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace PDFinium.App.Services;

/// <summary>
/// One window per user on Windows and Linux: a second launch (double-clicking another PDF) hands
/// its files to the running copy, which opens them as tabs, and exits. macOS does this itself
/// and delivers files through activation instead.
/// </summary>
internal static class SingleInstance
{
    /// <summary>Per user, so two people signed in to one machine each get their own window.</summary>
    private static readonly string UserPipe = "PDFinium-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName)))[..16];

    /// <summary>
    /// Empty for the app. The UI check sets its own value before the window opens, so its test
    /// sender and listener can never reach a copy of PDFinium the user has running.
    /// </summary>
    internal static string Channel { get; set; } = "";

    private static string PipeName => Channel.Length == 0 ? UserPipe : UserPipe + "-" + Channel;

    /// <summary>
    /// Sends the files to a running copy. True when one took them: this launch should exit.
    /// </summary>
    public static bool TryForward(IEnumerable<string> args)
    {
        if (OperatingSystem.IsMacOS())
        {
            return false;
        }

        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(TimeSpan.FromMilliseconds(400));
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false));

            // Full paths: the running copy has its own working folder.
            foreach (var arg in args.Where(a => !a.StartsWith('-')))
            {
                writer.WriteLine(Path.GetFullPath(arg));
            }

            writer.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // Nobody listening: this is the first copy.
            return false;
        }
    }

    /// <summary>
    /// Takes files from later launches for the life of the app. <paramref name="received"/> runs
    /// on a background thread with the paths (empty when the launch had none: show the window).
    /// </summary>
    public static void Listen(Action<IReadOnlyList<string>> received)
    {
        if (OperatingSystem.IsMacOS())
        {
            return;
        }

        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    var paths = new List<string>();
                    while (reader.ReadLine() is { } line)
                    {
                        if (line.Length > 0)
                        {
                            paths.Add(line);
                        }
                    }

                    received(paths);
                }
                catch (IOException)
                {
                    // Another copy already owns the name, or a sender broke off: try again shortly.
                    Thread.Sleep(1000);
                }
            }
        })
        {
            IsBackground = true,
            Name = "PDFinium single instance",
        };
        thread.Start();
    }
}
