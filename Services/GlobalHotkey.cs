/**
 * geetRPCS - Hotkey Service
 * Manages global hotkey registration and callbacks
 */
/*
 * Copyright (c) 2026 geetcr4ck
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 */

using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace geetRPCS.Services
{
    internal class HotkeyMessageWindow : NativeWindow
    {
        private const int WM_HOTKEY = 0x0312;
        public event Action HotkeyPressed;
        public HotkeyMessageWindow()
        {
            this.CreateHandle(new CreateParams { Parent = IntPtr.Zero, Style = 0 });
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_HOTKEY) HotkeyPressed?.Invoke();
        }
    }
    internal class GlobalHotkey : IDisposable
    {
        private const int MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_WIN = 0x0008;
        private const int MOD_NOREPEAT = 0x4000;
        // Each hotkey owns its message window, so one fixed id per window is
        // enough (ids must stay within 0x0000-0xBFFF for applications).
        private const int HotkeyId = 1;
        private readonly HotkeyMessageWindow _window;
        private bool _isRegistered;
        public event Action HotkeyPressed;

        /// <summary>True when Windows accepted the combination (false = another
        /// program already owns it).</summary>
        public bool IsRegistered => _isRegistered;

        public GlobalHotkey(Keys modifiers, Keys key)
            : this(ToFlags(modifiers), (int)key) { }

        public GlobalHotkey(HotkeyGesture gesture)
            : this(gesture.Modifiers, gesture.VirtualKey) { }

        private GlobalHotkey(int fsModifiers, int vk)
        {
            _window = new HotkeyMessageWindow();
            _window.HotkeyPressed += () => HotkeyPressed?.Invoke();
            if (RegisterHotKey(_window.Handle, HotkeyId, fsModifiers | MOD_NOREPEAT, vk))
                _isRegistered = true;
            else
                System.Diagnostics.Debug.WriteLine("Failed to register hotkey. It may already be in use.");
        }

        private static int ToFlags(Keys modifiers)
        {
            int fs = 0;
            if (modifiers.HasFlag(Keys.Alt)) fs |= MOD_ALT;
            if (modifiers.HasFlag(Keys.Control)) fs |= MOD_CONTROL;
            if (modifiers.HasFlag(Keys.Shift)) fs |= MOD_SHIFT;
            if (modifiers.HasFlag(Keys.LWin) || modifiers.HasFlag(Keys.RWin)) fs |= MOD_WIN;
            return fs;
        }

        /// <summary>Checks whether a combination is free right now by registering
        /// and immediately releasing it. Call while geetRPCS's own shortcuts are
        /// suspended, or they count as "taken".</summary>
        public static bool IsAvailable(HotkeyGesture gesture)
        {
            using var probe = new GlobalHotkey(gesture);
            return probe.IsRegistered;
        }

        public void Dispose()
        {
            if (_isRegistered)
            {
                UnregisterHotKey(_window.Handle, HotkeyId);
                _isRegistered = false;
            }
            _window.DestroyHandle();
        }
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
