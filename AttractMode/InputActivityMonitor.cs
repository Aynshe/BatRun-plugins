#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace RetroBatAttractMode
{
    /// <summary>
    /// Simulate l'entrée clavier/souris générée par Attract Mode avec un marqueur
    /// personnalisé. Les hooks ignorent uniquement ce marqueur, ce qui évite de
    /// confondre nos propres actions avec une activité utilisateur réelle.
    /// </summary>
    public static class InputSimulator
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_SCANCODE = 0x0008;

        private const int WHEEL_DELTA = 120;

        private static readonly IntPtr OwnInputMarker =
            new IntPtr(unchecked((int)0x41545241)); // "ATRA"

        public static long OwnInputMarkerLong => OwnInputMarker.ToInt64();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        private static readonly HashSet<string> LoggedInputActions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool SendInputChecked(INPUT[] inputs, string action)
        {
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            bool success = sent == (uint)inputs.Length;
            int error = success ? 0 : Marshal.GetLastWin32Error();

            // Les succès sont journalisés une fois par action pour conserver une
            // preuve de l'injection sans remplir le log à chaque cran de roue.
            // Chaque échec est toujours journalisé avec l'erreur Win32.
            if (!success || LoggedInputActions.Add(action))
            {
                Program.WriteLog($"[Input] {action} | SendInput={sent}/{inputs.Length} | Win32Error={error}");
            }

            return success;
        }

        private static bool IsExtendedKey(ushort virtualKey)
        {
            return virtualKey == 0x25 || // LEFT
                   virtualKey == 0x26 || // UP
                   virtualKey == 0x27 || // RIGHT
                   virtualKey == 0x28;   // DOWN
        }

        public static bool SendWheelStep(int direction)
        {
            int delta = direction < 0 ? -WHEEL_DELTA : WHEEL_DELTA;
            INPUT[] inputs = new INPUT[1];
            inputs[0] = new INPUT { type = INPUT_MOUSE };
            inputs[0].U.mi = new MOUSEINPUT
            {
                mouseData = unchecked((uint)delta),
                dwFlags = MOUSEEVENTF_WHEEL,
                time = 0,
                dwExtraInfo = OwnInputMarker
            };

            return SendInputChecked(inputs, $"mouse wheel delta={delta}");
        }

        public static bool SendKeyDown(ushort virtualKey)
        {
            ushort scanCode = (ushort)MapVirtualKey(virtualKey, 0);
            bool useScanCode = scanCode != 0;
            uint flags = useScanCode ? KEYEVENTF_SCANCODE : 0;
            if (useScanCode && IsExtendedKey(virtualKey))
            {
                flags |= KEYEVENTF_EXTENDEDKEY;
            }

            INPUT[] inputs = new INPUT[1];
            inputs[0] = new INPUT { type = INPUT_KEYBOARD };
            inputs[0].U.ki = new KEYBDINPUT
            {
                wVk = useScanCode ? (ushort)0 : virtualKey,
                wScan = scanCode,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = OwnInputMarker
            };

            return SendInputChecked(
                inputs,
                $"key down vk=0x{virtualKey:X2} scan=0x{scanCode:X2} flags=0x{flags:X}");
        }

        public static bool SendKeyUp(ushort virtualKey)
        {
            ushort scanCode = (ushort)MapVirtualKey(virtualKey, 0);
            bool useScanCode = scanCode != 0;
            uint flags = KEYEVENTF_KEYUP | (useScanCode ? KEYEVENTF_SCANCODE : 0);
            if (useScanCode && IsExtendedKey(virtualKey))
            {
                flags |= KEYEVENTF_EXTENDEDKEY;
            }

            INPUT[] inputs = new INPUT[1];
            inputs[0] = new INPUT { type = INPUT_KEYBOARD };
            inputs[0].U.ki = new KEYBDINPUT
            {
                wVk = useScanCode ? (ushort)0 : virtualKey,
                wScan = scanCode,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = OwnInputMarker
            };

            return SendInputChecked(
                inputs,
                $"key up vk=0x{virtualKey:X2} scan=0x{scanCode:X2} flags=0x{flags:X}");
        }

        public static void SendKey(ushort virtualKey)
        {
            SendKeyDown(virtualKey);
            SendKeyUp(virtualKey);
        }

        public static void SendLeftClick()
        {
            INPUT[] inputs = new INPUT[2];
            inputs[0] = new INPUT { type = INPUT_MOUSE };
            inputs[0].U.mi = new MOUSEINPUT
            {
                dwFlags = MOUSEEVENTF_LEFTDOWN,
                time = 0,
                dwExtraInfo = OwnInputMarker
            };

            inputs[1] = new INPUT { type = INPUT_MOUSE };
            inputs[1].U.mi = new MOUSEINPUT
            {
                dwFlags = MOUSEEVENTF_LEFTUP,
                time = 0,
                dwExtraInfo = OwnInputMarker
            };

            SendInputChecked(inputs, "left click");
        }

        public static void SendRightClick()
        {
            INPUT[] inputs = new INPUT[2];
            inputs[0] = new INPUT { type = INPUT_MOUSE };
            inputs[0].U.mi = new MOUSEINPUT
            {
                dwFlags = MOUSEEVENTF_RIGHTDOWN,
                time = 0,
                dwExtraInfo = OwnInputMarker
            };

            inputs[1] = new INPUT { type = INPUT_MOUSE };
            inputs[1].U.mi = new MOUSEINPUT
            {
                dwFlags = MOUSEEVENTF_RIGHTUP,
                time = 0,
                dwExtraInfo = OwnInputMarker
            };

            SendInputChecked(inputs, "right click");
        }
    }

    /// <summary>
    /// Détecte l'activité clavier, souris et manettes de manière centralisée.
    /// Les méthodes de polling renvoient vrai dès qu'une source a produit une
    /// activité depuis l'appel précédent.
    /// </summary>
    public sealed class InputActivityMonitor : IDisposable
    {
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public IntPtr time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_QUIT = 0x0012;
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_MOUSEHOVER = 0x02A1;
        private const uint WM_MOUSELAST = 0x020E;
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_SYSKEYDOWN = 0x0104;

        private readonly LowLevelKeyboardProc _keyboardCallback;
        private readonly LowLevelMouseProc _mouseCallback;

        private IntPtr _keyboardHook = IntPtr.Zero;
        private IntPtr _mouseHook = IntPtr.Zero;
        private Thread _hookThread;
        private uint _hookThreadId;
        private bool _disposed;

        private int _keyboardSignal;
        private int _mouseSignal;
        private bool _keyboardHookAvailable;
        private bool _mouseHookAvailable;

        private POINT _lastCursorPosition;
        private bool _hasCursorPosition;

        private readonly XInputPoller _xInputPoller = new XInputPoller();
        private readonly WinMmJoystickPoller _winMmPoller = new WinMmJoystickPoller();
        private readonly SdlJoystickPoller _sdlPoller = new SdlJoystickPoller();

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        public InputActivityMonitor()
        {
            _keyboardCallback = KeyboardHookCallback;
            _mouseCallback = MouseHookCallback;
        }

        public void Initialize()
        {
            if (_hookThread != null || _disposed)
            {
                return;
            }

            // SDL doit être initialisé sur le thread principal.
            _sdlPoller.Initialize();

            _hookThread = new Thread(HookThreadLoop)
            {
                IsBackground = true,
                Name = "AttractMode input hooks"
            };
            _hookThread.Start();
        }

        public bool PollActivity()
        {
            return PollActivityDetailed(out _);
        }

        public bool PollActivityDetailed(out string activitySource)
        {
            bool active = false;
            string sourceBuilder = string.Empty;

            void AddSource(string source)
            {
                if (sourceBuilder.Length == 0)
                {
                    sourceBuilder = source;
                }
                else if (!sourceBuilder.Contains(source, StringComparison.OrdinalIgnoreCase))
                {
                    sourceBuilder += "+" + source;
                }
            }

            if (Interlocked.Exchange(ref _keyboardSignal, 0) != 0)
            {
                active = true;
                AddSource("keyboard");
            }

            if (Interlocked.Exchange(ref _mouseSignal, 0) != 0)
            {
                active = true;
                AddSource("mouse");
            }

            if (!_keyboardHookAvailable && PollKeyboardStateFallback())
            {
                active = true;
                AddSource("keyboard-fallback");
            }

            if (!_mouseHookAvailable && PollCursorPositionFallback())
            {
                active = true;
                AddSource("mouse-fallback");
            }

            if (_xInputPoller.Poll())
            {
                active = true;
                AddSource("xinput");
            }

            if (_winMmPoller.Poll())
            {
                active = true;
                AddSource("winmm");
            }

            if (_sdlPoller.Poll())
            {
                active = true;
                AddSource("sdl");
            }

            activitySource = sourceBuilder;
            return active;
        }

        private void HookThreadLoop()
        {
            _hookThreadId = GetCurrentThreadId();

            _mouseHook = SetMouseHook(_mouseCallback);
            _keyboardHook = SetKeyboardHook(_keyboardCallback);

            _mouseHookAvailable = _mouseHook != IntPtr.Zero;
            _keyboardHookAvailable = _keyboardHook != IntPtr.Zero;

            try
            {
                MSG msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            finally
            {
                if (_mouseHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_mouseHook);
                }

                if (_keyboardHook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_keyboardHook);
                }
            }
        }

        private static bool IsOwnInput(IntPtr extraInfo)
        {
            return extraInfo.ToInt64() == InputSimulator.OwnInputMarkerLong;
        }

        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && ((uint)wParam == WM_KEYDOWN || (uint)wParam == WM_SYSKEYDOWN))
            {
                try
                {
                    KBDLLHOOKSTRUCT data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    if (!IsOwnInput(data.dwExtraInfo))
                    {
                        Interlocked.Exchange(ref _keyboardSignal, 1);
                    }
                }
                catch
                {
                    Interlocked.Exchange(ref _keyboardSignal, 1);
                }
            }

            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                uint message = (uint)wParam.ToInt64();
                if (message >= WM_MOUSEMOVE && message <= WM_MOUSELAST)
                {
                    try
                    {
                        MSLLHOOKSTRUCT data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        if (!IsOwnInput(data.dwExtraInfo))
                        {
                            Interlocked.Exchange(ref _mouseSignal, 1);
                        }
                    }
                    catch
                    {
                        Interlocked.Exchange(ref _mouseSignal, 1);
                    }
                }
            }

            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private bool PollKeyboardStateFallback()
        {
            // Sert uniquement lorsque les hooks globaux ne peuvent pas être installés
            // (environnement verrouillé ou hook refusé).
            int[] virtualKeys =
            {
                0x20, 0x0D, 0x1B, 0x09, 0x10, 0x11, 0x12,
                0x25, 0x26, 0x27, 0x28,
                0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39,
                0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49, 0x4A, 0x4B, 0x4C, 0x4D,
                0x4E, 0x4F, 0x50, 0x51, 0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5A
            };

            foreach (int key in virtualKeys)
            {
                if ((GetAsyncKeyState(key) & 0x8000) != 0)
                {
                    return true;
                }
            }

            return false;
        }

        private bool PollCursorPositionFallback()
        {
            if (!GetCursorPos(out POINT current))
            {
                return false;
            }

            if (!_hasCursorPosition)
            {
                _lastCursorPosition = current;
                _hasCursorPosition = true;
                return false;
            }

            bool moved = current.X != _lastCursorPosition.X || current.Y != _lastCursorPosition.Y;
            _lastCursorPosition = current;
            return moved;
        }

        private IntPtr SetKeyboardHook(LowLevelKeyboardProc callback)
        {
            Process currentProcess = Process.GetCurrentProcess();
            if (currentProcess.MainModule == null)
            {
                return IntPtr.Zero;
            }

            return SetWindowsHookEx(
                WH_KEYBOARD_LL,
                callback,
                GetModuleHandle(currentProcess.MainModule.ModuleName),
                0);
        }

        private IntPtr SetMouseHook(LowLevelMouseProc callback)
        {
            Process currentProcess = Process.GetCurrentProcess();
            if (currentProcess.MainModule == null)
            {
                return IntPtr.Zero;
            }

            return SetWindowsHookEx(
                WH_MOUSE_LL,
                callback,
                GetModuleHandle(currentProcess.MainModule.ModuleName),
                0);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            try
            {
                if (_hookThread != null && _hookThread.IsAlive && _hookThreadId != 0)
                {
                    PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                }

                _hookThread?.Join(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
                // La fermeture est best effort ; les hooks sont supprimés par le système
                // quand le processus se termine.
            }

            _sdlPoller.Dispose();
        }

        // ====================================================================
        // XINPUT
        // ====================================================================
        private sealed class XInputPoller
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct XINPUT_STATE
            {
                public uint dwPacketNumber;
                public XINPUT_GAMEPAD Gamepad;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct XINPUT_GAMEPAD
            {
                public ushort wButtons;
                public byte bLeftTrigger;
                public byte bRightTrigger;
                public short sThumbLX;
                public short sThumbLY;
                public short sThumbRX;
                public short sThumbRY;
            }

            [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
            private static extern int XInputGetState14(int dwUserIndex, ref XINPUT_STATE pState);

            [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")]
            private static extern int XInputGetState13(int dwUserIndex, ref XINPUT_STATE pState);

            [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
            private static extern int XInputGetState910(int dwUserIndex, ref XINPUT_STATE pState);

            private const int LeftThumbDeadzone = 7849;
            private const int RightThumbDeadzone = 8689;
            private const int TriggerThreshold = 30;
            private const int AxisDelta = 3000;
            private const int MaxControllerCount = 4;

            private readonly bool[] _controllerPresent = new bool[MaxControllerCount];
            private readonly XINPUT_STATE?[] _lastState = new XINPUT_STATE?[MaxControllerCount];

            private bool _useXInput14 = true;
            private bool _useXInput13 = true;
            private bool _useXInput910 = true;

            public bool Poll()
            {
                bool active = false;

                for (int index = 0; index < MaxControllerCount; index++)
                {
                    XINPUT_STATE state = new XINPUT_STATE();
                    if (!GetState(index, ref state))
                    {
                        _controllerPresent[index] = false;
                        _lastState[index] = null;
                        continue;
                    }

                    if (!_controllerPresent[index])
                    {
                        _controllerPresent[index] = true;
                        _lastState[index] = state;

                        if (IsInitialStateActive(state))
                        {
                            active = true;
                        }

                        continue;
                    }

                    XINPUT_STATE previous = _lastState[index] ?? default;
                    if (IsStateActive(state, ref previous))
                    {
                        active = true;
                    }

                    _lastState[index] = state;
                }

                return active;
            }

            private bool IsInitialStateActive(XINPUT_STATE state)
            {
                return state.Gamepad.wButtons != 0 ||
                       state.Gamepad.bLeftTrigger > TriggerThreshold ||
                       state.Gamepad.bRightTrigger > TriggerThreshold ||
                       IsThumbActive(state.Gamepad.sThumbLX, state.Gamepad.sThumbLY, LeftThumbDeadzone) ||
                       IsThumbActive(state.Gamepad.sThumbRX, state.Gamepad.sThumbRY, RightThumbDeadzone);
            }

            private bool IsStateActive(XINPUT_STATE state, ref XINPUT_STATE previous)
            {
                if (state.Gamepad.wButtons != 0)
                {
                    return true;
                }

                if (state.Gamepad.bLeftTrigger > TriggerThreshold ||
                    state.Gamepad.bRightTrigger > TriggerThreshold)
                {
                    return true;
                }

                if (IsThumbActive(state.Gamepad.sThumbLX, state.Gamepad.sThumbLY, LeftThumbDeadzone) ||
                    IsThumbActive(state.Gamepad.sThumbRX, state.Gamepad.sThumbRY, RightThumbDeadzone))
                {
                    return true;
                }

                if (state.Gamepad.wButtons != previous.Gamepad.wButtons)
                {
                    return true;
                }

                return Math.Abs((int)state.Gamepad.sThumbLX - (int)previous.Gamepad.sThumbLX) >= AxisDelta ||
                       Math.Abs((int)state.Gamepad.sThumbLY - (int)previous.Gamepad.sThumbLY) >= AxisDelta ||
                       Math.Abs((int)state.Gamepad.sThumbRX - (int)previous.Gamepad.sThumbRX) >= AxisDelta ||
                       Math.Abs((int)state.Gamepad.sThumbRY - (int)previous.Gamepad.sThumbRY) >= AxisDelta;
            }

            private static bool IsThumbActive(short x, short y, int deadzone)
            {
                return Math.Abs((int)x) > deadzone || Math.Abs((int)y) > deadzone;
            }

            private bool GetState(int userIndex, ref XINPUT_STATE state)
            {
                if (_useXInput14)
                {
                    try
                    {
                        if (XInputGetState14(userIndex, ref state) == 0)
                        {
                            return true;
                        }
                    }
                    catch (DllNotFoundException) { _useXInput14 = false; }
                    catch (EntryPointNotFoundException) { _useXInput14 = false; }
                }

                if (_useXInput13)
                {
                    try
                    {
                        if (XInputGetState13(userIndex, ref state) == 0)
                        {
                            return true;
                        }
                    }
                    catch (DllNotFoundException) { _useXInput13 = false; }
                    catch (EntryPointNotFoundException) { _useXInput13 = false; }
                }

                if (_useXInput910)
                {
                    try
                    {
                        if (XInputGetState910(userIndex, ref state) == 0)
                        {
                            return true;
                        }
                    }
                    catch (DllNotFoundException) { _useXInput910 = false; }
                    catch (EntryPointNotFoundException) { _useXInput910 = false; }
                }

                return false;
            }
        }

        // ====================================================================
        // WINMM : couvre les manettes génériques et parfois les volants expose
        //         par le driver multimédia Windows.
        // ====================================================================
        private sealed class WinMmJoystickPoller
        {
            private const uint JOY_RETURNALL = 0x000000FF;
            private const int JOYERR_NOERROR = 0;
            private const uint JOYCAPS_HASR = 0x00000002;
            private const uint JOYCAPS_HASU = 0x00000004;
            private const uint JOYCAPS_HASV = 0x00000008;
            private const double AxisRelativeThreshold = 0.02;
            private const uint AxisAbsoluteThreshold = 1000;

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
            public struct JOYCAPS
            {
                public ushort wMid;
                public ushort wPid;

                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
                public string szPname;

                public uint wXmin;
                public uint wXmax;
                public uint wYmin;
                public uint wYmax;
                public uint wZmin;
                public uint wZmax;
                public uint wNumButtons;
                public uint wPeriodMin;
                public uint wPeriodMax;
                public uint wRmin;
                public uint wRmax;
                public uint wUmin;
                public uint wUmax;
                public uint wVmin;
                public uint wVmax;
                public uint wCaps;
                public uint wMaxAxes;
                public uint wNumAxes;
                public uint wMaxButtons;

                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
                public string szRegKey;

                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
                public string szOEMVxD;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct JOYINFOEX
            {
                public uint dwSize;
                public uint dwFlags;
                public uint dwXpos;
                public uint dwYpos;
                public uint dwZpos;
                public uint dwRpos;
                public uint dwUpos;
                public uint dwVpos;
                public uint dwButtons;
                public uint dwButtonNumber;
                public uint dwPOV;
                public uint dwReserved1;
                public uint dwReserved2;
            }

            [DllImport("winmm.dll", CharSet = CharSet.Ansi)]
            private static extern int joyGetNumDevs();

            [DllImport("winmm.dll", CharSet = CharSet.Ansi)]
            private static extern int joyGetDevCaps(uint uJoyID, ref JOYCAPS pjc, int cbjc);

            [DllImport("winmm.dll", CharSet = CharSet.Ansi)]
            private static extern int joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

            private readonly List<uint> _availableJoysticks = new List<uint>();
            private readonly Dictionary<uint, JOYCAPS> _capabilitiesById = new Dictionary<uint, JOYCAPS>();
            private readonly Dictionary<uint, JOYINFOEX> _lastJoystickInfo = new Dictionary<uint, JOYINFOEX>();

            private DateTime _lastDeviceScan = DateTime.MinValue;

            public bool Poll()
            {
                bool active = false;

                RefreshJoystickList();

                foreach (uint id in _availableJoysticks)
                {
                    if (!_capabilitiesById.TryGetValue(id, out JOYCAPS caps))
                    {
                        continue;
                    }

                    JOYINFOEX info = new JOYINFOEX
                    {
                        dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(),
                        dwFlags = JOY_RETURNALL
                    };

                    if (joyGetPosEx(id, ref info) != JOYERR_NOERROR)
                    {
                        continue;
                    }

                    if (_lastJoystickInfo.TryGetValue(id, out JOYINFOEX previous))
                    {
                        if (IsJoystickActive(caps, ref info, ref previous))
                        {
                            active = true;
                        }
                    }
                    else if (info.dwButtons != 0)
                    {
                        active = true;
                    }

                    _lastJoystickInfo[id] = info;
                }

                return active;
            }

            private void RefreshJoystickList()
            {
                if ((DateTime.UtcNow - _lastDeviceScan).TotalSeconds < 5 && _availableJoysticks.Count > 0)
                {
                    return;
                }

                _lastDeviceScan = DateTime.UtcNow;
                _availableJoysticks.Clear();
                _capabilitiesById.Clear();

                int deviceCount = joyGetNumDevs();
                if (deviceCount <= 0)
                {
                    _lastJoystickInfo.Clear();
                    return;
                }

                for (uint id = 0; id < deviceCount && id < 32; id++)
                {
                    JOYCAPS caps = new JOYCAPS();
                    if (joyGetDevCaps(id, ref caps, Marshal.SizeOf<JOYCAPS>()) != JOYERR_NOERROR)
                    {
                        continue;
                    }

                    JOYINFOEX info = new JOYINFOEX
                    {
                        dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(),
                        dwFlags = JOY_RETURNALL
                    };

                    if (joyGetPosEx(id, ref info) != JOYERR_NOERROR)
                    {
                        continue;
                    }

                    if (!_availableJoysticks.Contains(id))
                    {
                        _availableJoysticks.Add(id);
                    }

                    _capabilitiesById[id] = caps;
                    _lastJoystickInfo.Remove(id);
                }

                List<uint> disconnected = new List<uint>();
                foreach (uint id in _lastJoystickInfo.Keys)
                {
                    if (!_availableJoysticks.Contains(id))
                    {
                        disconnected.Add(id);
                    }
                }

                foreach (uint id in disconnected)
                {
                    _lastJoystickInfo.Remove(id);
                }
            }

            private static bool IsJoystickActive(JOYCAPS caps, ref JOYINFOEX current, ref JOYINFOEX previous)
            {
                if ((current.dwButtons & ~previous.dwButtons) != 0)
                {
                    return true;
                }

                if (current.dwButtons != previous.dwButtons)
                {
                    return true;
                }

                if (current.dwButtonNumber != previous.dwButtonNumber)
                {
                    return true;
                }

                if (AxisChanged(caps.wXmax, caps.wXmin, current.dwXpos, previous.dwXpos) ||
                    AxisChanged(caps.wYmax, caps.wYmin, current.dwYpos, previous.dwYpos) ||
                    AxisChanged(caps.wZmax, caps.wZmin, current.dwZpos, previous.dwZpos))
                {
                    return true;
                }

                if ((caps.wCaps & JOYCAPS_HASR) != 0)
                {
                    if (AxisChanged(caps.wRmax, caps.wRmin, current.dwRpos, previous.dwRpos))
                    {
                        return true;
                    }
                }

                if ((caps.wCaps & JOYCAPS_HASU) != 0)
                {
                    if (AxisChanged(caps.wUmax, caps.wUmin, current.dwUpos, previous.dwUpos))
                    {
                        return true;
                    }
                }

                if ((caps.wCaps & JOYCAPS_HASV) != 0)
                {
                    if (AxisChanged(caps.wVmax, caps.wVmin, current.dwVpos, previous.dwVpos))
                    {
                        return true;
                    }
                }

                return current.dwPOV != previous.dwPOV &&
                       current.dwPOV != 0xFFFFFFFF &&
                       previous.dwPOV != 0xFFFFFFFF;
            }

            private static bool AxisChanged(uint max, uint min, uint current, uint previous)
            {
                uint range = max > min ? max - min : 1;
                uint delta = current > previous ? current - previous : previous - current;

                double relative = (double)delta / range;
                return relative > AxisRelativeThreshold && delta > AxisAbsoluteThreshold;
            }
        }

        // ====================================================================
        // SDL2 / SDL3
        // ====================================================================
        private sealed class SdlJoystickPoller : IDisposable
        {
            private const uint SDL_INIT_JOYSTICK = 0x00000200;
            private const uint SDL_INIT_GAMECONTROLLER = 0x00002000;
            private const byte SDL_HAT_CENTERED = 0;
            private const short SDL_AXIS_DELTA = 500;
            private const int MaxJoysticks = 16;

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl2Init(uint flags);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl2NumJoysticks();

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl2JoystickInstanceId(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate IntPtr Sdl2JoystickOpen(int deviceIndex);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void Sdl2JoystickClose(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate short Sdl2JoystickGetAxis(IntPtr joystick, int axis);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte Sdl2JoystickGetHat(IntPtr joystick, int hat);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte Sdl2JoystickGetButton(IntPtr joystick, int button);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl2JoystickNumAxes(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl2JoystickNumHats(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl2JoystickNumButtons(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void Sdl2JoystickUpdate();

            [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
            private delegate int Sdl2SetHint(string name, string value);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            [return: MarshalAs(UnmanagedType.I1)]
            private delegate bool Sdl3InitSubSystem(uint flags);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate IntPtr Sdl3GetJoysticks(out int count);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate IntPtr Sdl3OpenJoystick(uint instanceId);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void Sdl3CloseJoystick(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate short Sdl3GetJoystickAxis(IntPtr joystick, int axis);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte Sdl3GetJoystickHat(IntPtr joystick, int hat);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate byte Sdl3GetJoystickButton(IntPtr joystick, int button);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl3GetNumJoystickAxes(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl3GetNumJoystickHats(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int Sdl3GetNumJoystickButtons(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void Sdl3UpdateJoysticks();

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate uint Sdl3GetJoystickId(IntPtr joystick);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void Sdl3Free(IntPtr memory);

            private sealed class JoystickState
            {
                public uint? InstanceId;
                public int DeviceIndex;
                public IntPtr Handle;
                public int AxisCount;
                public int ButtonCount;
                public int HatCount;
                public short[] Axes = new short[16];
                public byte[] Buttons = new byte[128];
                public byte[] Hats = new byte[8];
            }

            private IntPtr _library;
            private bool _isSdl3;
            private bool _initialized;
            private bool _available;
            private bool _disposed;

            private Sdl2Init _sdl2Init;
            private Sdl2NumJoysticks _sdl2NumJoysticks;
            private Sdl2JoystickOpen _sdl2JoystickOpen;
            private Sdl2JoystickClose _sdl2JoystickClose;
            private Sdl2JoystickGetAxis _sdl2GetAxis;
            private Sdl2JoystickGetHat _sdl2GetHat;
            private Sdl2JoystickGetButton _sdl2GetButton;
            private Sdl2JoystickNumAxes _sdl2NumAxes;
            private Sdl2JoystickNumHats _sdl2NumHats;
            private Sdl2JoystickNumButtons _sdl2NumButtons;
            private Sdl2JoystickUpdate _sdl2UpdateJoysticks;
            private Sdl2SetHint _sdl2SetHint;

            private Sdl3InitSubSystem _sdl3InitSubSystem;
            private Sdl3GetJoysticks _sdl3GetJoysticks;
            private Sdl3OpenJoystick _sdl3OpenJoystick;
            private Sdl3CloseJoystick _sdl3CloseJoystick;
            private Sdl3GetJoystickAxis _sdl3GetAxis;
            private Sdl3GetJoystickHat _sdl3GetHat;
            private Sdl3GetJoystickButton _sdl3GetButton;
            private Sdl3GetNumJoystickAxes _sdl3NumAxes;
            private Sdl3GetNumJoystickHats _sdl3NumHats;
            private Sdl3GetNumJoystickButtons _sdl3NumButtons;
            private Sdl3UpdateJoysticks _sdl3UpdateJoysticks;
            private Sdl3GetJoystickId _sdl3GetJoystickId;
            private Sdl3Free _sdl3Free;

            private readonly List<JoystickState> _joysticks = new List<JoystickState>();

            public void Initialize()
            {
                if (_initialized)
                {
                    return;
                }

                _initialized = true;

                string exeDirectory = AppDomain.CurrentDomain.BaseDirectory;
                string sdl3Path = Path.Combine(exeDirectory, "SDL3.dll");
                string sdl2Path = Path.Combine(exeDirectory, "SDL2.dll");

                bool sdl3Ready = false;

                if (File.Exists(sdl3Path))
                {
                    _library = LoadLibrary(sdl3Path);
                    if (_library != IntPtr.Zero)
                    {
                        _isSdl3 = true;
                        InitializeSdl3();

                        sdl3Ready = _available;
                        if (!sdl3Ready)
                        {
                            // SDL3 est présent mais inutilisable : on tente SDL2 si fourni.
                            FreeLibrary(_library);
                            _library = IntPtr.Zero;
                            _isSdl3 = false;
                        }
                    }
                }

                if (!sdl3Ready && File.Exists(sdl2Path))
                {
                    _library = LoadLibrary(sdl2Path);
                    if (_library != IntPtr.Zero)
                    {
                        _isSdl3 = false;
                        InitializeSdl2();
                    }
                }
            }

            private void InitializeSdl3()
            {
                _sdl3InitSubSystem = LoadDelegate<Sdl3InitSubSystem>("SDL_InitSubSystem");
                _sdl3GetJoysticks = LoadDelegate<Sdl3GetJoysticks>("SDL_GetJoysticks");
                _sdl3OpenJoystick = LoadDelegate<Sdl3OpenJoystick>("SDL_OpenJoystick");
                _sdl3CloseJoystick = LoadDelegate<Sdl3CloseJoystick>("SDL_CloseJoystick");
                _sdl3GetAxis = LoadDelegate<Sdl3GetJoystickAxis>("SDL_GetJoystickAxis");
                _sdl3GetHat = LoadDelegate<Sdl3GetJoystickHat>("SDL_GetJoystickHat");
                _sdl3GetButton = LoadDelegate<Sdl3GetJoystickButton>("SDL_GetJoystickButton");
                _sdl3NumAxes = LoadDelegate<Sdl3GetNumJoystickAxes>("SDL_GetNumJoystickAxes");
                _sdl3NumHats = LoadDelegate<Sdl3GetNumJoystickHats>("SDL_GetNumJoystickHats");
                _sdl3NumButtons = LoadDelegate<Sdl3GetNumJoystickButtons>("SDL_GetNumJoystickButtons");
                _sdl3UpdateJoysticks = LoadDelegate<Sdl3UpdateJoysticks>("SDL_UpdateJoysticks");
                _sdl3GetJoystickId = LoadDelegate<Sdl3GetJoystickId>("SDL_GetJoystickID");
                _sdl3Free = LoadDelegate<Sdl3Free>("SDL_free");

                if (_sdl3InitSubSystem == null ||
                    _sdl3GetJoysticks == null ||
                    _sdl3OpenJoystick == null ||
                    _sdl3GetAxis == null ||
                    _sdl3GetButton == null)
                {
                    return;
                }

                try
                {
                    _available = _sdl3InitSubSystem(SDL_INIT_JOYSTICK);
                }
                catch
                {
                    _available = false;
                }
            }

            private void InitializeSdl2()
            {
                _sdl2Init = LoadDelegate<Sdl2Init>("SDL_Init");
                _sdl2NumJoysticks = LoadDelegate<Sdl2NumJoysticks>("SDL_NumJoysticks");
                _sdl2JoystickOpen = LoadDelegate<Sdl2JoystickOpen>("SDL_JoystickOpen");
                _sdl2JoystickClose = LoadDelegate<Sdl2JoystickClose>("SDL_JoystickClose");
                _sdl2GetAxis = LoadDelegate<Sdl2JoystickGetAxis>("SDL_JoystickGetAxis");
                _sdl2GetHat = LoadDelegate<Sdl2JoystickGetHat>("SDL_JoystickGetHat");
                _sdl2GetButton = LoadDelegate<Sdl2JoystickGetButton>("SDL_JoystickGetButton");
                _sdl2NumAxes = LoadDelegate<Sdl2JoystickNumAxes>("SDL_JoystickNumAxes");
                _sdl2NumHats = LoadDelegate<Sdl2JoystickNumHats>("SDL_JoystickNumHats");
                _sdl2NumButtons = LoadDelegate<Sdl2JoystickNumButtons>("SDL_JoystickNumButtons");
                _sdl2UpdateJoysticks = LoadDelegate<Sdl2JoystickUpdate>("SDL_JoystickUpdate");
                _sdl2SetHint = LoadDelegate<Sdl2SetHint>("SDL_SetHint");

                if (_sdl2Init == null ||
                    _sdl2NumJoysticks == null ||
                    _sdl2JoystickOpen == null ||
                    _sdl2GetAxis == null ||
                    _sdl2GetButton == null)
                {
                    return;
                }

                try
                {
                    _sdl2SetHint?.Invoke("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
                    _available = _sdl2Init(SDL_INIT_JOYSTICK | SDL_INIT_GAMECONTROLLER) == 0;
                }
                catch
                {
                    _available = false;
                }
            }

            public bool Poll()
            {
                if (!_available || _disposed)
                {
                    return false;
                }

                try
                {
                    return _isSdl3 ? PollSdl3() : PollSdl2();
                }
                catch
                {
                    return false;
                }
            }

            private bool PollSdl3()
            {
                _sdl3UpdateJoysticks?.Invoke();

                int count = 0;
                IntPtr idsPointer = IntPtr.Zero;

                if (_sdl3GetJoysticks != null)
                {
                    idsPointer = _sdl3GetJoysticks(out count);
                }

                if (idsPointer != IntPtr.Zero)
                {
                    try
                    {
                        int maximum = count < MaxJoysticks ? count : MaxJoysticks;
                        for (int i = 0; i < maximum; i++)
                        {
                            uint instanceId = (uint)Marshal.ReadInt32(idsPointer, i * sizeof(uint));
                            UpdateOrOpenJoystickSdl3(instanceId);
                        }
                    }
                    finally
                    {
                        _sdl3Free?.Invoke(idsPointer);
                    }
                }

                RemoveStaleJoysticks();
                bool active = false;

                foreach (JoystickState joystick in _joysticks)
                {
                    if (joystick.Handle == IntPtr.Zero)
                    {
                        continue;
                    }

                    if (PollSdl3JoystickState(joystick))
                    {
                        active = true;
                    }
                }

                return active;
            }

            private void UpdateOrOpenJoystickSdl3(uint instanceId)
            {
                JoystickState existing = _joysticks.Find(j => j.InstanceId == instanceId);
                if (existing != null)
                {
                    return;
                }

                IntPtr handle = _sdl3OpenJoystick(instanceId);
                if (handle == IntPtr.Zero)
                {
                    return;
                }

                JoystickState state = new JoystickState
                {
                    InstanceId = instanceId,
                    Handle = handle,
                    AxisCount = ClampCount(_sdl3NumAxes?.Invoke(handle) ?? 0),
                    HatCount = ClampCount(_sdl3NumHats?.Invoke(handle) ?? 0),
                    ButtonCount = ClampCount(_sdl3NumButtons?.Invoke(handle) ?? 0)
                };

                InitializeStateBaselineSdl3(state);
                _joysticks.Add(state);
            }

            private void InitializeStateBaselineSdl3(JoystickState state)
            {
                for (int axis = 0; axis < state.AxisCount; axis++)
                {
                    state.Axes[axis] = _sdl3GetAxis(state.Handle, axis);
                }

                for (int hat = 0; hat < state.HatCount; hat++)
                {
                    state.Hats[hat] = _sdl3GetHat(state.Handle, hat);
                }

                for (int button = 0; button < state.ButtonCount; button++)
                {
                    state.Buttons[button] = _sdl3GetButton(state.Handle, button);
                }
            }

            private bool PollSdl3JoystickState(JoystickState joystick)
            {
                bool active = false;

                for (int button = 0; button < joystick.ButtonCount; button++)
                {
                    byte pressed = _sdl3GetButton(joystick.Handle, button);
                    byte previous = joystick.Buttons[button];

                    if (pressed != 0 && previous == 0)
                    {
                        active = true;
                    }

                    joystick.Buttons[button] = pressed;
                }

                for (int hat = 0; hat < joystick.HatCount; hat++)
                {
                    byte value = _sdl3GetHat(joystick.Handle, hat);
                    byte previous = joystick.Hats[hat];

                    if (value != previous)
                    {
                        active = true;
                    }

                    joystick.Hats[hat] = value;
                }

                for (int axis = 0; axis < joystick.AxisCount; axis++)
                {
                    short value = _sdl3GetAxis(joystick.Handle, axis);
                    short previous = joystick.Axes[axis];
                    short delta = (short)Math.Abs((int)value - (int)previous);

                    if (delta > SDL_AXIS_DELTA)
                    {
                        active = true;
                    }

                    joystick.Axes[axis] = value;
                }

                return active;
            }

            private bool PollSdl2()
            {
                _sdl2UpdateJoysticks?.Invoke();

                int count = _sdl2NumJoysticks();
                if (count <= 0)
                {
                    _joysticks.Clear();
                    return false;
                }

                if (count > MaxJoysticks)
                {
                    count = MaxJoysticks;
                }

                for (int index = 0; index < count; index++)
                {
                    JoystickState existing = _joysticks.Find(j => j.DeviceIndex == index);
                    if (existing != null)
                    {
                        continue;
                    }

                    IntPtr handle = _sdl2JoystickOpen(index);
                    if (handle == IntPtr.Zero)
                    {
                        continue;
                    }

                    JoystickState state = new JoystickState
                    {
                        DeviceIndex = index,
                        Handle = handle,
                        AxisCount = ClampCount(_sdl2NumAxes?.Invoke(handle) ?? 0),
                        HatCount = ClampCount(_sdl2NumHats?.Invoke(handle) ?? 0),
                        ButtonCount = ClampCount(_sdl2NumButtons?.Invoke(handle) ?? 0)
                    };

                    InitializeStateBaselineSdl2(state);
                    _joysticks.Add(state);
                }

                bool active = false;
                foreach (JoystickState joystick in _joysticks)
                {
                    if (joystick.Handle == IntPtr.Zero)
                    {
                        continue;
                    }

                    if (PollSdl2JoystickState(joystick))
                    {
                        active = true;
                    }
                }

                return active;
            }

            private void InitializeStateBaselineSdl2(JoystickState state)
            {
                for (int axis = 0; axis < state.AxisCount; axis++)
                {
                    state.Axes[axis] = _sdl2GetAxis(state.Handle, axis);
                }

                for (int hat = 0; hat < state.HatCount; hat++)
                {
                    state.Hats[hat] = _sdl2GetHat(state.Handle, hat);
                }

                for (int button = 0; button < state.ButtonCount; button++)
                {
                    state.Buttons[button] = _sdl2GetButton(state.Handle, button);
                }
            }

            private bool PollSdl2JoystickState(JoystickState joystick)
            {
                bool active = false;

                for (int button = 0; button < joystick.ButtonCount; button++)
                {
                    byte pressed = _sdl2GetButton(joystick.Handle, button);
                    byte previous = joystick.Buttons[button];

                    if (pressed != 0 && previous == 0)
                    {
                        active = true;
                    }

                    joystick.Buttons[button] = pressed;
                }

                for (int hat = 0; hat < joystick.HatCount; hat++)
                {
                    byte value = _sdl2GetHat(joystick.Handle, hat);
                    byte previous = joystick.Hats[hat];

                    if (value != previous)
                    {
                        active = true;
                    }

                    joystick.Hats[hat] = value;
                }

                for (int axis = 0; axis < joystick.AxisCount; axis++)
                {
                    short value = _sdl2GetAxis(joystick.Handle, axis);
                    short previous = joystick.Axes[axis];
                    short delta = (short)Math.Abs((int)value - (int)previous);

                    if (delta > SDL_AXIS_DELTA)
                    {
                        active = true;
                    }

                    joystick.Axes[axis] = value;
                }

                return active;
            }

            private void RemoveStaleJoysticks()
            {
                List<JoystickState> stale = new List<JoystickState>();

                foreach (JoystickState joystick in _joysticks)
                {
                    if (joystick.Handle == IntPtr.Zero)
                    {
                        stale.Add(joystick);
                    }
                }

                foreach (JoystickState joystick in stale)
                {
                    _joysticks.Remove(joystick);
                }
            }

            private static int ClampCount(int value)
            {
                if (value < 0)
                {
                    return 0;
                }

                return value > 16 ? 16 : value;
            }

            private T LoadDelegate<T>(string entryPoint) where T : class
            {
                if (_library == IntPtr.Zero)
                {
                    return null;
                }

                IntPtr function = GetProcAddress(_library, entryPoint);
                if (function == IntPtr.Zero)
                {
                    return null;
                }

                return (T)(object)Marshal.GetDelegateForFunctionPointer(function, typeof(T));
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
            private static extern IntPtr LoadLibrary(string lpFileName);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool FreeLibrary(IntPtr module);

            [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
            private static extern IntPtr GetProcAddress(IntPtr module, string procedureName);

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _available = false;

                foreach (JoystickState joystick in _joysticks)
                {
                    if (joystick.Handle == IntPtr.Zero)
                    {
                        continue;
                    }

                    try
                    {
                        if (_isSdl3 && _sdl3CloseJoystick != null)
                        {
                            _sdl3CloseJoystick(joystick.Handle);
                        }
                        else if (!_isSdl3 && _sdl2JoystickClose != null)
                        {
                            _sdl2JoystickClose(joystick.Handle);
                        }
                    }
                    catch
                    {
                    }
                }

                _joysticks.Clear();

                if (_library != IntPtr.Zero)
                {
                    FreeLibrary(_library);
                    _library = IntPtr.Zero;
                }
            }
        }
    }
}