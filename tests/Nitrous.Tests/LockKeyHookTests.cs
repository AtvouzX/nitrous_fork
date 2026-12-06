using Nitrous.Enums;
using Nitrous.Hooks;
using Nitrous.Interop;
using Xunit;

namespace Nitrous.Tests;

public class LockKeyHookTests
{
    [Fact]
    public void TryProcessLockKey_WhenTrackingDisabled_IgnoresLockKeys()
    {
        using var hook = new NitroKeyHook(installHook: false);
        hook.LockKeyTrackingEnabled = false;

        bool fired = hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1000, _ => false, out _, out _);

        Assert.False(fired);
    }

    [Fact]
    public void TryProcessLockKey_InvertsPrePressToggleState_ForCapsAndNumLock()
    {
        using var hook = new NitroKeyHook(installHook: false) { LockKeyTrackingEnabled = true };

        bool capsOnFired = hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1000, _ => false, out var capsKind, out bool capsState);
        Assert.True(capsOnFired);
        Assert.Equal(LockKeyKind.CapsLock, capsKind);
        Assert.True(capsState);

        Assert.False(hook.TryProcessLockKey(User32.WM_KEYUP, User32.VK_CAPITAL, 1020, _ => true, out _, out _));

        bool capsOffFired = hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1200, _ => true, out capsKind, out capsState);
        Assert.True(capsOffFired);
        Assert.Equal(LockKeyKind.CapsLock, capsKind);
        Assert.False(capsState);

        bool numOnFired = hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_NUMLOCK, 1300, _ => false, out var numKind, out bool numState);
        Assert.True(numOnFired);
        Assert.Equal(LockKeyKind.NumLock, numKind);
        Assert.True(numState);
    }

    [Fact]
    public void TryProcessLockKey_SuppressesKeyHoldAutoRepeat_AndRecoversAfterKeyUpOrTimeout()
    {
        using var hook = new NitroKeyHook(installHook: false) { LockKeyTrackingEnabled = true };

        Assert.True(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1000, _ => false, out _, out _));
        // Auto-repeat while held within 1000ms must not re-fire
        Assert.False(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1300, _ => true, out _, out _));
        Assert.False(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1600, _ => true, out _, out _));

        // Missed key-up recovers once gap exceeds 1000ms
        Assert.True(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 2700, _ => true, out _, out bool afterTimeoutState));
        Assert.False(afterTimeoutState);

        // SYSKEYUP also releases the key for the next press
        Assert.False(hook.TryProcessLockKey(User32.WM_SYSKEYUP, User32.VK_CAPITAL, 2750, _ => false, out _, out _));
        Assert.True(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 2800, _ => false, out _, out bool afterSysKeyUp));
        Assert.True(afterSysKeyUp);
    }

    [Fact]
    public void TryProcessLockKey_IgnoresUnrelatedAndScrollLockKeys_AndTracksCapsNumIndependently()
    {
        using var hook = new NitroKeyHook(installHook: false) { LockKeyTrackingEnabled = true };

        // Scroll Lock (0x91) and 'A' (0x41) are ignored
        Assert.False(hook.TryProcessLockKey(User32.WM_KEYDOWN, 0x91, 1000, _ => false, out _, out _));
        Assert.False(hook.TryProcessLockKey(User32.WM_KEYDOWN, 0x41, 1050, _ => false, out _, out _));

        // Holding Caps Lock does not suppress Num Lock
        Assert.True(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1100, _ => false, out _, out _));
        Assert.True(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_NUMLOCK, 1120, _ => false, out var numKind, out bool numOn));
        Assert.Equal(LockKeyKind.NumLock, numKind);
        Assert.True(numOn);
    }

    [Fact]
    public void LockKeyTrackingEnabled_DisablingWhileHeld_ResetsHoldStateForNextEnable()
    {
        using var hook = new NitroKeyHook(installHook: false) { LockKeyTrackingEnabled = true };

        Assert.True(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1000, _ => false, out _, out _));

        // Disable before WM_KEYUP, then re-enable within the 1000ms repeat window
        hook.LockKeyTrackingEnabled = false;
        hook.LockKeyTrackingEnabled = true;

        Assert.True(hook.TryProcessLockKey(User32.WM_KEYDOWN, User32.VK_CAPITAL, 1200, _ => true, out var kind, out bool nextState));
        Assert.Equal(LockKeyKind.CapsLock, kind);
        Assert.False(nextState);
    }
}
