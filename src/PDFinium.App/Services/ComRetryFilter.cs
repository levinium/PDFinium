using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PDFinium.App.Services;

/// <summary>
/// Retries calls an Office program turns away while it is busy (loading a document, or in use by
/// someone at the keyboard): without it, the first such call fails with RPC_E_CALL_REJECTED
/// (0x80010001) or RPC_E_SERVERCALL_RETRYLATER (0x8001010A). Register on the STA thread that
/// makes the calls, and dispose on the same thread when done.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ComRetryFilter : ComRetryFilter.IOleMessageFilter, IDisposable
{
    private const int SERVERCALL_ISHANDLED = 0;
    private const int SERVERCALL_REJECTED = 1;
    private const int SERVERCALL_RETRYLATER = 2;
    private const int PENDINGMSG_WAITDEFPROCESS = 2;

    private readonly int _giveUpAfterMs;
    private IOleMessageFilter? _previous;
    private bool _registered;

    private ComRetryFilter(int giveUpAfterMs) => _giveUpAfterMs = giveUpAfterMs;

    /// <summary>Retries turned-away calls for up to <paramref name="giveUpAfter"/> each.</summary>
    public static ComRetryFilter Register(TimeSpan giveUpAfter)
    {
        var filter = new ComRetryFilter((int)giveUpAfter.TotalMilliseconds);
        if (CoRegisterMessageFilter(filter, out filter._previous) == 0)
        {
            filter._registered = true;
        }

        return filter;
    }

    public void Dispose()
    {
        if (_registered)
        {
            _registered = false;
            CoRegisterMessageFilter(_previous, out _);
        }
    }

    int IOleMessageFilter.HandleInComingCall(int callType, nint taskCaller, int tickCount, nint interfaceInfo) => SERVERCALL_ISHANDLED;

    /// <summary>A busy server: try again in a quarter second, until the time is up (-1 cancels the call).</summary>
    int IOleMessageFilter.RetryRejectedCall(nint taskCallee, int tickCount, int rejectType) =>
        rejectType is SERVERCALL_REJECTED or SERVERCALL_RETRYLATER && tickCount < _giveUpAfterMs ? 250 : -1;

    int IOleMessageFilter.MessagePending(nint taskCallee, int tickCount, int pendingType) => PENDINGMSG_WAITDEFPROCESS;

    [DllImport("ole32.dll")]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter? newFilter, out IOleMessageFilter? oldFilter);

    [ComImport]
    [Guid("00000016-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IOleMessageFilter
    {
        [PreserveSig]
        int HandleInComingCall(int callType, nint taskCaller, int tickCount, nint interfaceInfo);

        [PreserveSig]
        int RetryRejectedCall(nint taskCallee, int tickCount, int rejectType);

        [PreserveSig]
        int MessagePending(nint taskCallee, int tickCount, int pendingType);
    }
}
