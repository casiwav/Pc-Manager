namespace Fosheptic.Scanner.SystemTools;

internal sealed class SingleInstanceGuard : IDisposable
{
    internal const string DefaultMutexName = @"Local\Fosheptic_SingleInstance_v1";
    internal const string DefaultActivationEventName = @"Local\Fosheptic_Activate_v1";
    private const string ExitEventSuffix = "_Exit";

    private readonly object _sync = new();
    private readonly string _activationEventName;
    private readonly Mutex _mutex;
    private readonly ManualResetEventSlim _stopEvent = new(false);
    private EventWaitHandle? _activationEvent;
    private EventWaitHandle? _exitEvent;
    private Thread? _listenerThread;
    private bool _ownsMutex;
    private bool _disposed;

    internal SingleInstanceGuard(string? mutexName = null, string? activationEventName = null)
    {
        var resolvedMutexName = string.IsNullOrWhiteSpace(mutexName)
            ? DefaultMutexName
            : mutexName.Trim();
        _activationEventName = string.IsNullOrWhiteSpace(activationEventName)
            ? DefaultActivationEventName
            : activationEventName.Trim();

        _mutex = new Mutex(initiallyOwned: true, resolvedMutexName, out var createdNew);
        if (createdNew)
        {
            _ownsMutex = true;
        }
        else
        {
            try
            {
                if (_mutex.WaitOne(0))
                {
                    // Re-entered on the same thread that already owns the live mutex.
                    _mutex.ReleaseMutex();
                }
                _ownsMutex = false;
            }
            catch (AbandonedMutexException)
            {
                // Previous primary instance exited unexpectedly; we now own the mutex.
                _ownsMutex = true;
            }
        }

        if (_ownsMutex && OperatingSystem.IsWindows())
        {
            try
            {
                _activationEvent = new EventWaitHandle(
                    initialState: false,
                    mode: EventResetMode.AutoReset,
                    name: _activationEventName);
            }
            catch
            {
                _activationEvent = null;
            }

            try
            {
                // Created now, so an exit request made during startup is not lost.
                _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, _activationEventName + ExitEventSuffix);
            }
            catch
            {
                _exitEvent = null;
            }
        }
    }

    /// <summary>
    /// Asks a running instance to close completely and waits until it has released the instance mutex.
    /// Returns true when no instance is left.
    /// </summary>
    internal static bool RequestRunningInstanceExit(TimeSpan timeout, string? mutexName = null, string? activationEventName = null)
    {
        if (!OperatingSystem.IsWindows()) return true;
        var mutex = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName.Trim();
        var activation = string.IsNullOrWhiteSpace(activationEventName) ? DefaultActivationEventName : activationEventName.Trim();

        try
        {
            if (!IsMutexPresent(mutex)) return true;
            if (!EventWaitHandle.TryOpenExisting(activation + ExitEventSuffix, out var exit)) return false;
            using (exit)
                _ = exit.Set();

            var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            while (IsMutexPresent(mutex))
            {
                if (Environment.TickCount64 >= deadline) return false;
                Thread.Sleep(100);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsMutexPresent(string name)
    {
        if (!OperatingSystem.IsWindows() || !Mutex.TryOpenExisting(name, out var existing)) return false;
        existing.Dispose();
        return true;
    }

    internal bool IsPrimaryInstance => _ownsMutex && !_disposed;

    internal bool TrySignalPrimaryInstance()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            if (EventWaitHandle.TryOpenExisting(_activationEventName, out var existing))
            {
                using (existing)
                {
                    return existing.Set();
                }
            }
        }
        catch
        {
            // Ignore when primary activation handle is unavailable.
        }

        return false;
    }

    internal void StartListeningForActivation(Action onActivate, Action? onExit = null)
    {
        ArgumentNullException.ThrowIfNull(onActivate);

        lock (_sync)
        {
            if (_disposed || !_ownsMutex || _listenerThread is not null)
                return;

            if (_activationEvent is null && OperatingSystem.IsWindows())
            {
                try
                {
                    _activationEvent = new EventWaitHandle(
                        initialState: false,
                        mode: EventResetMode.AutoReset,
                        name: _activationEventName);
                }
                catch
                {
                    return;
                }
            }

            if (_activationEvent is null)
                return;

            var thread = new Thread(() => ListenLoop(onActivate, onExit))
            {
                IsBackground = true,
                Name = "Fosheptic-SingleInstanceListener"
            };
            _listenerThread = thread;
            thread.Start();
        }
    }

    private void ListenLoop(Action onActivate, Action? onExit)
    {
        var waitHandles = new List<WaitHandle> { _stopEvent.WaitHandle, _activationEvent! };
        if (_exitEvent is not null && onExit is not null)
            waitHandles.Add(_exitEvent);
        var handles = waitHandles.ToArray();

        while (!_disposed)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (AbandonedMutexException)
            {
                break;
            }

            if (signaled == 0 || _disposed)
                break;

            if (signaled is 1 or 2)
            {
                try
                {
                    if (signaled == 2) onExit!();
                    else onActivate();
                }
                catch
                {
                    // Never crash background listener from callback exceptions.
                }
            }
        }
    }

    public void Dispose()
    {
        Thread? threadToJoin;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _stopEvent.Set();
            threadToJoin = _listenerThread;
            _listenerThread = null;
        }

        if (threadToJoin is not null && threadToJoin.IsAlive && Thread.CurrentThread != threadToJoin)
        {
            try { threadToJoin.Join(500); } catch { }
        }

        try { _activationEvent?.Dispose(); } catch { }
        _activationEvent = null;

        try { _exitEvent?.Dispose(); } catch { }
        _exitEvent = null;

        try { _stopEvent.Dispose(); } catch { }

        if (_ownsMutex)
        {
            _ownsMutex = false;
            try { _mutex.ReleaseMutex(); } catch { }
        }

        try { _mutex.Dispose(); } catch { }
    }
}
