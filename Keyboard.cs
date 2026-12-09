using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MacroTeclas
{
    internal sealed class KeyCapture
    {
        public readonly Action<KeyStroke> Complete;
        public readonly bool AllowMouse;

        public KeyCapture(Action<KeyStroke> complete, bool allowMouse)
        {
            Complete = complete;
            AllowMouse = allowMouse;
        }
    }

    internal sealed class InputHook : IDisposable
    {
        private const int KeyboardLowLevel = 13;
        private const int MouseLowLevel = 14;
        private const int XButtonDown = 0x020B;
        private const int XButtonUp = 0x020C;
        private const uint QuitMessage = 0x12;
        private readonly HashSet<int> keysDown = new HashSet<int>();
        private readonly HashSet<int> swallowed = new HashSet<int>();
        private readonly Action<Guid> toggle;
        private readonly NativeKeyboard.HookCallback keyboardCallback;
        private readonly NativeKeyboard.HookCallback mouseCallback;
        private volatile Dictionary<int, Guid> shortcuts = new Dictionary<int, Guid>();
        private KeyCapture capture;
        private Thread thread;
        private uint threadId;
        private int startupError;

        public bool MouseReady { get; private set; }

        public InputHook(Action<Guid> toggle)
        {
            this.toggle = toggle;
            keyboardCallback = OnKeyboard;
            mouseCallback = OnMouse;
        }

        public void Start()
        {
            using (var ready = new ManualResetEvent(false))
            {
                thread = new Thread(delegate() { Listen(ready); });
                thread.IsBackground = true;
                thread.Name = "Atalhos do MacroTeclas";
                thread.Start();
                ready.WaitOne();
            }

            if (startupError != 0) throw new Win32Exception(startupError);
        }

        public void SetShortcuts(IEnumerable<MacroDefinition> macros)
        {
            var bindings = new Dictionary<int, Guid>();
            foreach (var macro in macros)
            {
                if (!macro.Disabled && macro.Shortcut != null) bindings.Add(macro.Shortcut.Identity, macro.Id);
            }
            shortcuts = bindings;
        }

        public void SetCapture(KeyCapture request)
        {
            Interlocked.Exchange(ref capture, request);
        }

        public void Dispose()
        {
            if (thread == null) return;
            if (thread.IsAlive) NativeKeyboard.PostThreadMessage(threadId, QuitMessage, UIntPtr.Zero, IntPtr.Zero);
            thread.Join();
            thread = null;
        }

        private void Listen(ManualResetEvent ready)
        {
            threadId = NativeKeyboard.GetCurrentThreadId();
            NativeKeyboard.Message message;
            NativeKeyboard.PeekMessage(out message, IntPtr.Zero, 0, 0, 0);
            IntPtr module = NativeKeyboard.GetModuleHandle(null);
            IntPtr hook = NativeKeyboard.SetWindowsHookEx(KeyboardLowLevel, keyboardCallback, module, 0);
            if (hook == IntPtr.Zero) startupError = Math.Max(1, Marshal.GetLastWin32Error());
            IntPtr mouse = hook == IntPtr.Zero ? IntPtr.Zero : NativeKeyboard.SetWindowsHookEx(MouseLowLevel, mouseCallback, module, 0);
            MouseReady = mouse != IntPtr.Zero;
            ready.Set();
            if (hook == IntPtr.Zero) return;

            try
            {
                while (NativeKeyboard.GetMessage(out message, IntPtr.Zero, 0, 0) > 0)
                {
                    NativeKeyboard.DispatchMessage(ref message);
                }
            }
            finally
            {
                if (mouse != IntPtr.Zero) NativeKeyboard.UnhookWindowsHookEx(mouse);
                NativeKeyboard.UnhookWindowsHookEx(hook);
            }
        }

        private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
        {
            if (code == 0)
            {
                var key = (NativeKeyboard.HookKey)Marshal.PtrToStructure(data, typeof(NativeKeyboard.HookKey));
                if (key.ExtraInfo != NativeKeyboard.PlaybackMarker)
                {
                    var stroke = new KeyStroke { VirtualKey = (int)key.VirtualKey, ScanCode = (int)key.ScanCode & 0xFF, Extended = (key.Flags & 1) != 0 };
                    if (HandleInput(stroke, (key.Flags & 0x80) != 0)) return new IntPtr(1);
                }
            }

            return NativeKeyboard.CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            int type = message.ToInt32();
            if (code == 0 && (type == XButtonDown || type == XButtonUp))
            {
                var input = (NativeKeyboard.HookMouse)Marshal.PtrToStructure(data, typeof(NativeKeyboard.HookMouse));
                int button = (int)(input.MouseData >> 16);
                if (input.ExtraInfo != NativeKeyboard.PlaybackMarker && (button == MouseButtonId.Side1 || button == MouseButtonId.Side2)
                    && HandleInput(new KeyStroke { MouseButton = button }, type == XButtonUp))
                {
                    return new IntPtr(1);
                }
            }
            return NativeKeyboard.CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private bool HandleInput(KeyStroke stroke, bool released)
        {
            int identity = stroke.Identity;
            if (released)
            {
                keysDown.Remove(identity);
                return swallowed.Remove(identity);
            }

            if (!keysDown.Add(identity)) return swallowed.Contains(identity);

            var pending = Volatile.Read(ref capture);
            if (pending != null && (stroke.MouseButton == 0 || pending.AllowMouse) && NativeKeyboard.IsEditorInFront()
                && Interlocked.CompareExchange(ref capture, null, pending) == pending)
            {
                swallowed.Add(identity);
                pending.Complete(stroke);
                return true;
            }

            Guid macro;
            if (!shortcuts.TryGetValue(identity, out macro) || NativeKeyboard.IsEditorInFront()
                || (stroke.MouseButton == 0 && NativeKeyboard.ModifierIsDown()))
            {
                return false;
            }

            swallowed.Add(identity);
            toggle(macro);
            return true;
        }
    }

    internal static class NativeKeyboard
    {
        private const uint InputMouse = 0;
        private const uint InputKeyboard = 1;
        private const uint MouseLeftDown = 0x0002;
        private const uint MouseRightDown = 0x0008;
        private const uint MouseMiddleDown = 0x0020;
        private const uint MouseXDown = 0x0080;
        private const uint ExtendedKey = 1;
        private const uint KeyUp = 2;
        private const uint UseScanCode = 8;
        private static readonly int InputSize = Marshal.SizeOf(typeof(Input));
        private static readonly uint OwnProcess = GetCurrentProcessId();
        public static readonly UIntPtr PlaybackMarker = new UIntPtr(0x4d54434c);

        public static bool TryTap(KeyStroke key)
        {
            if (key.MouseButton != 0 && !HasClickTarget()) return false;
            var down = BuildInput(key, false);
            var up = BuildInput(key, true);
            uint sent = SendInput(2, new[] { down, up }, InputSize);
            if (sent == 1) SendInput(1, new[] { up }, InputSize);
            return sent == 2;
        }

        public static bool TrySetInputState(KeyStroke key, bool released)
        {
            if (!released && key.MouseButton != 0 && !HasClickTarget()) return false;
            return SendInput(1, new[] { BuildInput(key, released) }, InputSize) == 1;
        }

        private static Input BuildInput(KeyStroke key, bool released)
        {
            if (key.MouseButton != 0) return BuildMouseInput(key.MouseButton, released);

            bool useScan = key.ScanCode != 0 && key.VirtualKey != 0x13 && key.VirtualKey != 0x2C;
            return new Input
            {
                Type = InputKeyboard,
                Data = new InputData
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = useScan ? (ushort)0 : (ushort)key.VirtualKey,
                        ScanCode = useScan ? (ushort)key.ScanCode : (ushort)0,
                        Flags = (useScan ? UseScanCode : 0u) | (key.Extended ? ExtendedKey : 0u) | (released ? KeyUp : 0u),
                        ExtraInfo = PlaybackMarker
                    }
                }
            };
        }

        private static Input BuildMouseInput(int button, bool released)
        {
            uint downFlag;
            uint mouseData = 0;
            switch (button)
            {
                case MouseButtonId.Left: downFlag = MouseLeftDown; break;
                case MouseButtonId.Right: downFlag = MouseRightDown; break;
                case MouseButtonId.Middle: downFlag = MouseMiddleDown; break;
                case MouseButtonId.Side1:
                case MouseButtonId.Side2:
                    downFlag = MouseXDown;
                    mouseData = (uint)button;
                    break;
                default: throw new ArgumentOutOfRangeException("button");
            }

            // Each Win32 mouse-button up flag is the next bit after its down flag.
            return new Input
            {
                Type = InputMouse,
                Data = new InputData
                {
                    Mouse = new MouseInput { MouseData = mouseData, Flags = released ? downFlag << 1 : downFlag, ExtraInfo = PlaybackMarker }
                }
            };
        }

        public static bool IsEditorInFront()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            uint process;
            GetWindowThreadProcessId(foreground, out process);
            return process == OwnProcess;
        }

        public static bool HasPlaybackTarget()
        {
            return IsExternalWindow(GetForegroundWindow());
        }

        private static bool HasClickTarget()
        {
            Point cursor;
            return GetCursorPos(out cursor) && IsExternalWindow(WindowFromPoint(cursor));
        }

        private static bool IsExternalWindow(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            uint process;
            GetWindowThreadProcessId(window, out process);
            return process != 0 && process != OwnProcess;
        }

        public static bool ModifierIsDown()
        {
            return GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0
                || GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0;
        }

        public static string DisplayName(KeyStroke key)
        {
            if (key == null) return "Sem atalho";
            switch (key.MouseButton)
            {
                case MouseButtonId.Left: return "Clique esquerdo";
                case MouseButtonId.Right: return "Clique direito";
                case MouseButtonId.Middle: return "Clique do meio";
                case MouseButtonId.Side1: return "Mouse 4";
                case MouseButtonId.Side2: return "Mouse 5";
            }
            if (key.VirtualKey >= 0x70 && key.VirtualKey <= 0x87) return "F" + (key.VirtualKey - 0x6F);
            if (key.VirtualKey >= 0x60 && key.VirtualKey <= 0x69) return (key.VirtualKey - 0x60) + " (numérico)";
            switch (key.VirtualKey)
            {
                case 0x08: return "Backspace";
                case 0x09: return "Tab";
                case 0x0D: return key.Extended ? "Enter (numérico)" : "Enter";
                case 0x1B: return "Esc";
                case 0x20: return "Espaço";
                case 0x21: return "Page Up";
                case 0x22: return "Page Down";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "Seta esquerda";
                case 0x26: return "Seta para cima";
                case 0x27: return "Seta direita";
                case 0x28: return "Seta para baixo";
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
            }

            var name = new StringBuilder(64);
            int parameter = (key.ScanCode << 16) | (key.Extended ? 1 << 24 : 0);
            if (GetKeyNameText(parameter, name, name.Capacity) > 0) return name.ToString();
            return "Tecla " + key.VirtualKey;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct HookKey
        {
            public uint VirtualKey, ScanCode, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct HookMouse
        {
            public int X, Y;
            public uint MouseData, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Message
        {
            public IntPtr Window;
            public uint Id;
            public UIntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int X, Y;
            public uint Private;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public InputData Data;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputData
        {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MouseInput Mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort VirtualKey, ScanCode;
            public uint Flags, Time;
            public UIntPtr ExtraInfo;
        }

        // The native INPUT union is sized by MOUSEINPUT, including for keyboard events.
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X, Y;
            public uint MouseData, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        internal delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern IntPtr SetWindowsHookEx(int type, HookCallback callback, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        internal static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern int GetMessage(out Message message, IntPtr window, uint min, uint max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr DispatchMessage(ref Message message);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern bool PostThreadMessage(uint thread, uint message, UIntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetKeyNameText(int parameter, StringBuilder name, int capacity);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();
    }
}
