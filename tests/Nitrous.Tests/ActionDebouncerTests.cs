using System.Threading;
using Nitrous.Hooks;
using Nitrous.Mvvm;
using Xunit;

namespace Nitrous.Tests;

public class ActionDebouncerTests
{
    [Fact]
    public void Debounce_AfterDispose_DoesNotExecuteOrLeakTimer()
    {
        var debouncer = new ActionDebouncer();
        debouncer.Dispose();

        int calls = 0;
        debouncer.Debounce(20, () => Interlocked.Increment(ref calls));
        Thread.Sleep(80);

        Assert.Equal(0, calls);
    }

    [Fact]
    public void ForegroundAppWatcher_StartAfterDispose_ReturnsFalseSafely()
    {
        var watcher = new ForegroundAppWatcher();
        watcher.Dispose();

        Assert.False(watcher.Start());
    }
}
