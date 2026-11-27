using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VSCodeOverlay
{
    // Configuracoes em %APPDATA%\VSCodeOverlay\config.ini (formato chave=valor).
    internal sealed class Settings
    {
        public int Opacity = 70;
        public int DefaultOpacity = 70;
        public bool Separate = false;
        public int TextOpacity = 100;
        public int BackOpacity = 30;
        public int DefaultTextOpacity = 100;
        public int DefaultBackOpacity = 30;
        public MouseTrigger MouseToggle = MouseTrigger.Middle;
        public int Step = 5;
        public int MinOpacity = 5;
        public bool Topmost = true;
        public bool PanelVisible = true;
        public bool AutoActivate = false;
        public int PanelX = int.MinValue;
        public int PanelY = int.MinValue;
        public string ProcessNames = "Code;Code - Insiders;VSCodium;Cursor";
        public readonly Dictionary<HotkeyAction, string> Hotkeys = DefaultHotkeys();

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VSCodeOverlay"); }
        }

        public static string FilePath { get { return Path.Combine(Folder, "config.ini"); } }

        public static string StatePath { get { return Path.Combine(Folder, "state.ini"); } }

        // Evita Ctrl+Alt+letra: no teclado ABNT2 isso equivale a AltGr (/, ?, €...).
        public static Dictionary<HotkeyAction, string> DefaultHotkeys()
        {
            Dictionary<HotkeyAction, string> keys = new Dictionary<HotkeyAction, string>();
            keys.Add(HotkeyAction.IncreaseOpacity, "Ctrl+Alt+PageUp");
            keys.Add(HotkeyAction.DecreaseOpacity, "Ctrl+Alt+PageDown");
            keys.Add(HotkeyAction.ToggleMode, "Ctrl+Alt+F8");
            keys.Add(HotkeyAction.ToggleTopmost, "Ctrl+Alt+F9");
            keys.Add(HotkeyAction.DefaultOpacity, "Ctrl+Alt+F10");
            keys.Add(HotkeyAction.TogglePanel, "Ctrl+Alt+F11");
            keys.Add(HotkeyAction.ToggleOverlay, "Ctrl+Alt+F12");
            keys.Add(HotkeyAction.IncreaseBackground, "Ctrl+Alt+Shift+PageUp");
            keys.Add(HotkeyAction.DecreaseBackground, "Ctrl+Alt+Shift+PageDown");
            return keys;
        }

        public static Dictionary<string, string> ReadPairs(string path)
        {
            Dictionary<string, string> pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int separator = line.IndexOf('=');
                if (separator <= 0 || line.TrimStart().StartsWith("#")) continue;
                pairs[line.Substring(0, separator).Trim()] = line.Substring(separator + 1).Trim();
            }
            return pairs;
        }

        // Grava em arquivo temporario antes, para nunca deixar um arquivo pela metade.
        public static void WriteAtomic(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                Dictionary<string, string> p = ReadPairs(FilePath);
                s.MinOpacity = Number(p, "MinOpacity", s.MinOpacity, 2, 50);
                s.Opacity = Number(p, "Opacity", s.Opacity, s.MinOpacity, 100);
                s.DefaultOpacity = Number(p, "DefaultOpacity", s.DefaultOpacity, s.MinOpacity, 100);
                s.Step = Number(p, "Step", s.Step, 1, 25);
                s.Separate = Flag(p, "Separate", s.Separate);
                s.TextOpacity = Number(p, "TextOpacity", s.TextOpacity, s.MinOpacity, 100);
                s.BackOpacity = Number(p, "BackOpacity", s.BackOpacity, 0, 100);
                s.DefaultTextOpacity = Number(p, "DefaultTextOpacity", s.DefaultTextOpacity, s.MinOpacity, 100);
                s.DefaultBackOpacity = Number(p, "DefaultBackOpacity", s.DefaultBackOpacity, 0, 100);
                s.MouseToggle = (MouseTrigger)Number(p, "MouseToggle", (int)s.MouseToggle, 0, 5);
                s.Topmost = Flag(p, "Topmost", s.Topmost);
                s.PanelVisible = Flag(p, "PanelVisible", s.PanelVisible);
                s.AutoActivate = Flag(p, "AutoActivate", s.AutoActivate);
                s.PanelX = Number(p, "PanelX", s.PanelX, int.MinValue, int.MaxValue);
                s.PanelY = Number(p, "PanelY", s.PanelY, int.MinValue, int.MaxValue);
                string value;
                if (p.TryGetValue("ProcessNames", out value) && value.Length > 0) s.ProcessNames = value;
                foreach (HotkeyAction action in Enum.GetValues(typeof(HotkeyAction)))
                    if (p.TryGetValue("Hotkey." + action.ToString(), out value)) s.Hotkeys[action] = value;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            StringBuilder b = new StringBuilder();
            b.AppendLine("# VS Code Overlay - edite com o programa fechado");
            b.AppendLine("Opacity=" + Opacity);
            b.AppendLine("DefaultOpacity=" + DefaultOpacity);
            b.AppendLine("Step=" + Step);
            b.AppendLine("Separate=" + Separate);
            b.AppendLine("TextOpacity=" + TextOpacity);
            b.AppendLine("BackOpacity=" + BackOpacity);
            b.AppendLine("DefaultTextOpacity=" + DefaultTextOpacity);
            b.AppendLine("DefaultBackOpacity=" + DefaultBackOpacity);
            b.AppendLine("MouseToggle=" + (int)MouseToggle);
            b.AppendLine("MinOpacity=" + MinOpacity);
            b.AppendLine("Topmost=" + Topmost);
            b.AppendLine("PanelVisible=" + PanelVisible);
            b.AppendLine("AutoActivate=" + AutoActivate);
            b.AppendLine("PanelX=" + PanelX);
            b.AppendLine("PanelY=" + PanelY);
            b.AppendLine("ProcessNames=" + ProcessNames);
            foreach (KeyValuePair<HotkeyAction, string> pair in Hotkeys)
                b.AppendLine("Hotkey." + pair.Key.ToString() + "=" + pair.Value);
            try { WriteAtomic(FilePath, b.ToString()); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static int Number(Dictionary<string, string> p, string key, int fallback, int min, int max)
        {
            string text;
            int value;
            if (!p.TryGetValue(key, out text) || !int.TryParse(text, out value)) return fallback;
            return Math.Max(min, Math.Min(max, value));
        }

        private static bool Flag(Dictionary<string, string> p, string key, bool fallback)
        {
            string text;
            bool value;
            if (!p.TryGetValue(key, out text) || !bool.TryParse(text, out value)) return fallback;
            return value;
        }
    }
}
