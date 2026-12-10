namespace PDFinium.App.ViewModels;

/// <summary>
/// Progress shown in the status bar that stops once disposed. <see cref="Progress{T}"/> delivers
/// each report later on the UI thread, so the last ones can arrive after the job has finished
/// and replace its closing message with "page 2 of 2…", which then looks stuck.
/// </summary>
public sealed class StatusProgress(Action<string> show, Func<int, string> text) : IProgress<int>, IDisposable
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private bool _done;

    public void Report(int value)
    {
        if (_context == null)
        {
            Show(value);
        }
        else
        {
            _context.Post(_ => Show(value), null);
        }
    }

    private void Show(int value)
    {
        if (!_done)
        {
            show(text(value));
        }
    }

    /// <summary>Call on the UI thread when the job ends, before its closing message.</summary>
    public void Dispose() => _done = true;
}
