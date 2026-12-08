using System.Collections.Concurrent;

namespace PDFinium.Pdfium;

/// <summary>
/// The one thread that talks to PDFium. PDFium keeps global state and is not thread-safe, so
/// every call is queued here and runs in order. The library is initialised on first use.
/// </summary>
public static class PdfiumThread
{
    private static readonly BlockingCollection<Action> Queue = new();
    private static readonly Lazy<Thread> Worker = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    private static Thread Start()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "PDFium" };
        thread.Start();
        return thread;
    }

    private static void Run()
    {
        Native.FPDF_InitLibrary();
        foreach (var work in Queue.GetConsumingEnumerable())
        {
            work();
        }
    }

    /// <summary>True when called from the PDFium thread itself.</summary>
    public static bool IsCurrent => Worker.IsValueCreated && Thread.CurrentThread == Worker.Value;

    /// <summary>Runs <paramref name="work"/> on the PDFium thread.</summary>
    public static Task<T> Invoke<T>(Func<T> work, CancellationToken cancel = default)
    {
        if (IsCurrent)
        {
            return Task.FromResult(work());
        }

        _ = Worker.Value;
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(() =>
        {
            if (cancel.IsCancellationRequested)
            {
                done.TrySetCanceled(cancel);
                return;
            }

            try
            {
                done.TrySetResult(work());
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        });
        return done.Task;
    }

    public static Task Invoke(Action work, CancellationToken cancel = default) =>
        Invoke<bool>(() => { work(); return true; }, cancel);
}
