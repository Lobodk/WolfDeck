using System;
using System.Security.Principal;
using System.Threading;
using System.Windows.Threading;

namespace WolfDeck;

internal sealed class DesktopInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activate;
    private RegisteredWaitHandle? registration;
    internal bool IsPrimary { get; }

    internal DesktopInstance(string? scope = null)
    {
        using var user = WindowsIdentity.GetCurrent();
        string prefix = @"Local\WolfDeck.Desktop." + (scope ?? user.User!.Value);
        activate = new(false, EventResetMode.AutoReset, prefix + ".Show");
        mutex = new(false, prefix);
        try { IsPrimary = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { IsPrimary = true; }
    }

    internal void RequestShow() => activate.Set();

    internal void Listen(Dispatcher dispatcher, Action show)
    {
        registration = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => { if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(show); },
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        registration?.Unregister(null);
        if (IsPrimary) mutex.ReleaseMutex();
        mutex.Dispose();
        activate.Dispose();
    }
}
