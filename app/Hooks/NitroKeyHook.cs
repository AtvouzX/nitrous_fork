using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Collections.Frozen;
using System.Threading;
using Nitrous.Enums;
using Nitrous.Interop;

namespace Nitrous.Hooks;

public sealed class LockKeyToggledEventArgs(LockKeyKind key, bool isOn) : EventArgs
{
    public LockKeyKind Key { get; } = key;
    public bool IsOn { get; } = isOn;
}

public partial class NitroKeyHook : IDisposable
{
    private const int WM_SYSKEYDOWN = 0x0104;
    private const long LockRepeatHoldWindowMs = 1000;

    private struct LockKeyHoldState
    {
        private bool _isDown;
        private long _lastEventTick;

        public bool TryAcceptPress(long nowTick, long holdWindowMs)
        {
            // Suppress OS key-repeat while held; allow recovery if a key-up was lost after >holdWindowMs.
            if (_isDown && nowTick - _lastEventTick <= holdWindowMs)
            {
                _lastEventTick = nowTick;
                return false;
            }

            _isDown = true;
            _lastEventTick = nowTick;
            return true;
        }

        public void Reset()
        {
            _isDown = false;
            _lastEventTick = 0;
        }
    }

    private IntPtr _hookID = IntPtr.Zero;
    private readonly User32.LowLevelKeyboardProc? _proc;
    private int _disposed;
    private volatile bool _trackLockKeys;
    private LockKeyHoldState _capsHold;
    private LockKeyHoldState _numHold;

    public event EventHandler? NitroKeyPressed;
    public event EventHandler<LockKeyToggledEventArgs>? LockKeyToggled;

    public bool LockKeyTrackingEnabled
    {
        get => _trackLockKeys;
        set
        {
            _trackLockKeys = value;
            if (!value)
            {
                _capsHold.Reset();
                _numHold.Reset();
            }
        }
    }

    private static readonly FrozenSet<uint> NitroScanCodes = new[] { 117u, 175u, 236u }.ToFrozenSet();

    public NitroKeyHook() : this(installHook: true)
    {
    }

    internal NitroKeyHook(bool installHook)
    {
        if (!installHook) return;

        _proc = HookCallback;
        _hookID = SetHook(_proc);
        if (_hookID == IntPtr.Zero)
        {
            Managers.LogManager.Warn("NitroKeyHook failed to install WH_KEYBOARD_LL hook.", "NitroKeyHook");
        }
        else
        {
            Managers.LogManager.Debug("NitroKeyHook installed WH_KEYBOARD_LL hook.", "NitroKeyHook");
        }
    }

    private static IntPtr SetHook(User32.LowLevelKeyboardProc proc)
    {
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        string? moduleName = curModule?.ModuleName;
        IntPtr hMod = string.IsNullOrEmpty(moduleName) ? IntPtr.Zero : Kernel32.GetModuleHandle(moduleName);
        return User32.SetWindowsHookEx(User32.WH_KEYBOARD_LL, proc, hMod, 0);
    }

    private long _lastTriggerTick = 0;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (Volatile.Read(ref _disposed) == 0 && nCode >= 0)
        {
            int msg = (int)wParam;
            bool isKeyDown = msg == User32.WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            bool isKeyUp = msg == User32.WM_KEYUP || msg == User32.WM_SYSKEYUP;

            if (isKeyDown || (_trackLockKeys && isKeyUp))
            {
                var kbd = Marshal.PtrToStructure<User32.KBDLLHOOKSTRUCT>(lParam);

                if (isKeyDown && NitroScanCodes.Contains(kbd.scanCode))
                {
                    long now = Environment.TickCount64;
                    // 500ms debounce to prevent multi-event flooding from single keypress
                    if (now - _lastTriggerTick > 500)
                    {
                        _lastTriggerTick = now;
                        Managers.LogManager.Info($"Physical Nitro key detected (scanCode: {kbd.scanCode}). Dispatching activation.", "NitroKeyHook");
                        // Asynchronously dispatch the event so the OS keyboard hook callback returns immediately
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            if (Volatile.Read(ref _disposed) == 0)
                                NitroKeyPressed?.Invoke(this, EventArgs.Empty);
                        });
                    }
                }

                if (_trackLockKeys &&
                    TryProcessLockKey(msg, kbd.vkCode, Environment.TickCount64, ReadKeyToggledState, out var lockKind, out var isOn))
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        if (Volatile.Read(ref _disposed) == 0)
                            LockKeyToggled?.Invoke(this, new LockKeyToggledEventArgs(lockKind, isOn));
                    });
                }
            }
        }

        return User32.CallNextHookEx(_hookID, nCode, wParam, lParam);
    }

    private static bool ReadKeyToggledState(uint vkCode) => (User32.GetKeyState((int)vkCode) & 1) != 0;

    internal bool TryProcessLockKey(
        int msg,
        uint vkCode,
        long nowTick,
        Func<uint, bool> isToggledReader,
        out LockKeyKind kind,
        out bool nextState)
    {
        kind = default;
        nextState = false;
        if (!_trackLockKeys) return false;

        bool isCaps;
        if (vkCode == User32.VK_CAPITAL)
        {
            isCaps = true;
            kind = LockKeyKind.CapsLock;
        }
        else if (vkCode == User32.VK_NUMLOCK)
        {
            isCaps = false;
            kind = LockKeyKind.NumLock;
        }
        else
        {
            return false;
        }

        ref LockKeyHoldState holdState = ref (isCaps ? ref _capsHold : ref _numHold);

        if (msg == User32.WM_KEYUP || msg == User32.WM_SYSKEYUP)
        {
            holdState.Reset();
            return false;
        }

        if (msg != User32.WM_KEYDOWN && msg != WM_SYSKEYDOWN)
        {
            return false;
        }

        if (!holdState.TryAcceptPress(nowTick, LockRepeatHoldWindowMs))
        {
            return false;
        }

        // WH_KEYBOARD_LL receives WM_KEYDOWN before Windows flips the key toggle bit.
        nextState = !isToggledReader(vkCode);
        return true;
    }

    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_hookID != IntPtr.Zero)
        {
            User32.UnhookWindowsHookEx(_hookID);
            _hookID = IntPtr.Zero;
        }
        Managers.LogManager.Debug("NitroKeyHook unhooked.", "NitroKeyHook");
    }
}
