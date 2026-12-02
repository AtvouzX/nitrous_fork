using System;
using System.Threading;

namespace Nitrous.Mvvm;

public class ActionDebouncer : IDisposable
{
    private readonly TimerCallback _callback;
    private System.Threading.Timer? _timer;
    private Action? _pendingAction;
    private readonly object _lock = new();
    private bool _disposed;

    public ActionDebouncer()
    {
        _callback = _ =>
        {
            Action? action;
            lock (_lock)
            {
                if (_disposed) return;
                action = _pendingAction;
                _pendingAction = null;
            }
            action?.Invoke();
        };
    }

    public void Debounce(int milliseconds, Action action)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _pendingAction = action;
            if (_timer == null)
            {
                _timer = new System.Threading.Timer(_callback, null, milliseconds, Timeout.Infinite);
            }
            else
            {
                _timer.Change(milliseconds, Timeout.Infinite);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _pendingAction = null;
        }
    }
}
