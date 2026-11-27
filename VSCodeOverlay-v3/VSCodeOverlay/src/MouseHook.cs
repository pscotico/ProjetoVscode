using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace VSCodeOverlay
{
    internal enum MouseTrigger
    {
        None = 0,
        Middle = 1,
        Back = 2,
        Forward = 3,
        CtrlMiddle = 4,
        CtrlAltLeft = 5
    }

    // Gancho global de mouse. Intercepta somente o botao escolhido e somente
    // com o Overlay ativo; todo o resto passa direto.
    internal sealed class MouseHook : IDisposable
    {
        private const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        private const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
        private const int VK_CONTROL = 0x11, VK_MENU = 0x12;

        private readonly Settings settings;
        private readonly Func<bool> enabled;
        private readonly Action<Point> clicked;
        private readonly Native.MouseProc callback; // referencia mantida viva
        private readonly IntPtr hook;
        private int pendingUp;

        public MouseHook(Settings settings, Func<bool> enabled, Action<Point> clicked)
        {
            this.settings = settings;
            this.enabled = enabled;
            this.clicked = clicked;
            callback = OnMouse;
            hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, callback, Native.GetModuleHandle(null), 0);
        }

        public bool Installed { get { return hook != IntPtr.Zero; } }

        private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int message = wParam.ToInt32();
                // Engole tambem a soltura do botao cujo clique foi interceptado.
                if (pendingUp != 0 && message == pendingUp)
                {
                    pendingUp = 0;
                    return new IntPtr(1);
                }
                if (message == WM_LBUTTONDOWN || message == WM_MBUTTONDOWN || message == WM_XBUTTONDOWN)
                {
                    Native.MSLLHOOKSTRUCT data = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    if (Matches(message, (int)(data.mouseData >> 16)) && enabled())
                    {
                        pendingUp = message == WM_LBUTTONDOWN ? WM_LBUTTONUP
                            : message == WM_MBUTTONDOWN ? WM_MBUTTONUP : WM_XBUTTONUP;
                        clicked(new Point(data.pt.X, data.pt.Y));
                        return new IntPtr(1);
                    }
                }
            }
            return Native.CallNextHookEx(hook, code, wParam, lParam);
        }

        private bool Matches(int message, int extraButton)
        {
            bool control = (Native.GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool alt = (Native.GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            switch (settings.MouseToggle)
            {
                case MouseTrigger.Middle: return message == WM_MBUTTONDOWN && !control && !alt;
                case MouseTrigger.Back: return message == WM_XBUTTONDOWN && extraButton == 1;
                case MouseTrigger.Forward: return message == WM_XBUTTONDOWN && extraButton == 2;
                case MouseTrigger.CtrlMiddle: return message == WM_MBUTTONDOWN && control;
                case MouseTrigger.CtrlAltLeft: return message == WM_LBUTTONDOWN && control && alt;
                default: return false;
            }
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
        }
    }
}
