using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SoundpadApp
{
    public class HotkeyManager : IDisposable
    {
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;

        private IntPtr _hookId = IntPtr.Zero;
        private readonly LowLevelKeyboardProc _proc;
        private readonly Dictionary<string, Action> _bindings = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new object();
        private bool _suspended = false;

        public bool Suspended
        {
            get { return _suspended; }
            set { _suspended = value; }
        }

        public HotkeyManager()
        {
            _proc = HookCallback;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        public void SetBindings(Dictionary<string, Action> bindings)
        {
            lock (_lock)
            {
                _bindings.Clear();
                foreach (KeyValuePair<string, Action> kv in bindings)
                {
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                        _bindings[kv.Key] = kv.Value;
                }
            }
        }

        public static string FormatHotkey(Keys key, bool ctrl, bool alt, bool shift)
        {
            if (key == Keys.None || key == Keys.ControlKey || key == Keys.LControlKey || key == Keys.RControlKey ||
                key == Keys.ShiftKey || key == Keys.LShiftKey || key == Keys.RShiftKey ||
                key == Keys.Menu || key == Keys.LMenu || key == Keys.RMenu)
                return string.Empty;

            List<string> parts = new List<string>();
            if (ctrl) parts.Add("Ctrl");
            if (alt) parts.Add("Alt");
            if (shift) parts.Add("Shift");
            parts.Add(key.ToString());
            return string.Join("+", parts.ToArray());
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && !_suspended && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                int vkCode = Marshal.ReadInt32(lParam);
                Keys key = (Keys)vkCode;

                bool ctrl = (GetAsyncKeyState(Keys.ControlKey) & 0x8000) != 0;
                bool alt = (GetAsyncKeyState(Keys.Menu) & 0x8000) != 0;
                bool shift = (GetAsyncKeyState(Keys.ShiftKey) & 0x8000) != 0;

                string combo = FormatHotkey(key, ctrl, alt, shift);
                if (!string.IsNullOrEmpty(combo))
                {
                    Action callback = null;
                    lock (_lock)
                    {
                        _bindings.TryGetValue(combo, out callback);
                    }
                    if (callback != null)
                    {
                        try { callback(); } catch { }
                    }
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(Keys vKey);
    }
}
