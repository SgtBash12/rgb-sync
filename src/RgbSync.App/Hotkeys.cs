using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace RgbSync.App;

/// <summary>System-wide keyboard shortcuts (RegisterHotKey). They work whichever program is in front.</summary>
public sealed class Hotkeys : IDisposable
{
    public const uint Alt = 0x1, Ctrl = 0x2, NoRepeat = 0x4000;
    private const int WM_HOTKEY = 0x0312;

    private readonly HwndSource _source;
    private readonly Dictionary<int, Action> _actions = new();
    private int _nextId = 0x5200;

    public Hotkeys()
    {
        _source = new HwndSource(new HwndSourceParameters("Control Center hotkeys") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    /// <summary>Registers a shortcut. Returns false when another program already uses it.</summary>
    public bool Register(uint modifiers, System.Windows.Input.Key key, Action action)
    {
        int vk = System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
        int id = _nextId++;
        if (!RegisterHotKey(_source.Handle, id, modifiers | NoRepeat, (uint)vk)) return false;
        _actions[id] = action;
        return true;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            action();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
