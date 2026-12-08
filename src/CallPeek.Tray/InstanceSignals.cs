namespace CallPeek.Tray;

/// <summary>Named events through which a second CallPeek process talks to the running one.</summary>
internal static class InstanceSignals
{
    public const string ShowSettings = @"Local\CallPeek.ShowSettings";
    public const string Quit = @"Local\CallPeek.Quit";

    /// <summary>Returns false if no running copy is listening.</summary>
    public static bool Send(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return false;
        using (signal) return signal.Set();
    }

    public static IDisposable Listen(string name, Action action)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        var wait = ThreadPool.RegisterWaitForSingleObject(
            signal, (_, _) => action(), null, Timeout.Infinite, executeOnlyOnce: false);
        return new Listener(signal, wait);
    }

    private sealed class Listener(EventWaitHandle signal, RegisteredWaitHandle wait) : IDisposable
    {
        public void Dispose()
        {
            wait.Unregister(null);
            signal.Dispose();
        }
    }
}
