using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace VSCodeOverlay
{
    internal enum HotkeyAction
    {
        IncreaseOpacity = 0,
        DecreaseOpacity = 1,
        ToggleMode = 2,
        ToggleTopmost = 3,
        DefaultOpacity = 4,
        TogglePanel = 5,
        ToggleOverlay = 6,
        IncreaseBackground = 7,
        DecreaseBackground = 8
    }

    internal sealed class Hotkey
    {
        public uint Modifiers;
        public Keys Key;

        public static bool TryParse(string text, out Hotkey hotkey)
        {
            hotkey = null;
            if (string.IsNullOrEmpty(text)) return false;
            Hotkey result = new Hotkey();
            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                string lower = part.ToLowerInvariant();
                if (lower == "ctrl") result.Modifiers |= Native.MOD_CONTROL;
                else if (lower == "alt") result.Modifiers |= Native.MOD_ALT;
                else if (lower == "shift") result.Modifiers |= Native.MOD_SHIFT;
                else if (lower == "win") result.Modifiers |= Native.MOD_WIN;
                else if (result.Key != Keys.None) return false;
                else if (lower == "pageup") result.Key = Keys.PageUp;
                else if (lower == "pagedown") result.Key = Keys.PageDown;
                else if (part.Length == 1 && part[0] >= '0' && part[0] <= '9') result.Key = (Keys)((int)Keys.D0 + (part[0] - '0'));
                else
                {
                    if (part.Length == 0 || char.IsDigit(part[0])) return false;
                    try { result.Key = (Keys)Enum.Parse(typeof(Keys), part, true); }
                    catch (ArgumentException) { return false; }
                }
            }
            if (result.Key == Keys.None) return false;
            // Sem modificador, so teclas F: evita "sequestrar" uma letra no Windows inteiro.
            bool functionKey = result.Key >= Keys.F1 && result.Key <= Keys.F24;
            if (result.Modifiers == 0 && !functionKey) return false;
            hotkey = result;
            return true;
        }

        public override string ToString()
        {
            List<string> parts = new List<string>();
            if ((Modifiers & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((Modifiers & Native.MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & Native.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((Modifiers & Native.MOD_WIN) != 0) parts.Add("Win");
            if (Key == Keys.PageUp) parts.Add("PageUp");
            else if (Key == Keys.PageDown) parts.Add("PageDown");
            else if (Key >= Keys.D0 && Key <= Keys.D9) parts.Add(((int)Key - (int)Keys.D0).ToString());
            else parts.Add(Key.ToString());
            return string.Join("+", parts.ToArray());
        }
    }

    // Janela invisivel que recebe WM_HOTKEY, mesmo com outro programa em primeiro plano.
    internal sealed class HotkeyManager : NativeWindow, IDisposable
    {
        private readonly List<int> registered = new List<int>();

        public event Action<HotkeyAction> Pressed;

        public HotkeyManager()
        {
            CreateHandle(new CreateParams());
        }

        public bool IsRegistered(HotkeyAction action)
        {
            return registered.Contains((int)action);
        }

        // Retorna a lista de atalhos que nao puderam ser registrados.
        public List<string> Register(Settings settings)
        {
            UnregisterAll();
            List<string> failures = new List<string>();
            foreach (HotkeyAction action in Enum.GetValues(typeof(HotkeyAction)))
            {
                string text = settings.Hotkeys[action];
                if (string.IsNullOrEmpty(text)) continue;
                Hotkey hotkey;
                if (!Hotkey.TryParse(text, out hotkey)) { failures.Add(text + " (inválido)"); continue; }
                uint modifiers = hotkey.Modifiers;
                bool repeats = action == HotkeyAction.IncreaseOpacity || action == HotkeyAction.DecreaseOpacity
                    || action == HotkeyAction.IncreaseBackground || action == HotkeyAction.DecreaseBackground;
                if (!repeats) modifiers |= Native.MOD_NOREPEAT;
                if (Native.RegisterHotKey(Handle, (int)action, modifiers, (uint)hotkey.Key)) registered.Add((int)action);
                else failures.Add(text + " (em uso por outro programa)");
            }
            return failures;
        }

        public void UnregisterAll()
        {
            foreach (int id in registered) Native.UnregisterHotKey(Handle, id);
            registered.Clear();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY && Pressed != null) Pressed((HotkeyAction)m.WParam.ToInt32());
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            UnregisterAll();
            DestroyHandle();
        }
    }
}
