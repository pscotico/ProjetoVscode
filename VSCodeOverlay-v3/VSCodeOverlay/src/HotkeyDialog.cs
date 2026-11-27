using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace VSCodeOverlay
{
    // Clique em um campo e pressione a combinacao desejada.
    internal sealed class HotkeyDialog : Form
    {
        private static readonly string[] Names = {
            "Aumentar letras / janela", "Diminuir letras / janela", "Alternar edição / fundo",
            "Sempre no topo", "Opacidade padrão", "Mostrar / ocultar painel", "Ativar / desativar Overlay",
            "Aumentar fundo (separado)", "Diminuir fundo (separado)" };

        private readonly Dictionary<HotkeyAction, TextBox> boxes = new Dictionary<HotkeyAction, TextBox>();
        private readonly Settings settings;

        public HotkeyDialog(Settings settings, float scale)
        {
            this.settings = settings;
            Text = "Atalhos globais";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size((int)(420 * scale), (int)(364 * scale));

            int y = 12;
            foreach (HotkeyAction action in Enum.GetValues(typeof(HotkeyAction)))
            {
                Label label = new Label();
                label.Text = Names[(int)action];
                label.SetBounds((int)(12 * scale), (int)((y + 3) * scale), (int)(180 * scale), (int)(22 * scale));
                TextBox box = new TextBox();
                box.ReadOnly = true;
                box.Text = settings.Hotkeys[action];
                box.SetBounds((int)(196 * scale), (int)(y * scale), (int)(212 * scale), (int)(24 * scale));
                box.KeyDown += CaptureKeys;
                Controls.Add(label);
                Controls.Add(box);
                boxes.Add(action, box);
                y += 30;
            }

            Label help = new Label();
            help.Text = "Delete desativa o atalho. Evite Ctrl+Alt+letra (conflita com AltGr no ABNT2).";
            help.SetBounds((int)(12 * scale), (int)(288 * scale), (int)(396 * scale), (int)(34 * scale));
            Controls.Add(help);

            Button defaults = MakeButton("Padrões", 12, scale);
            defaults.Click += delegate
            {
                foreach (KeyValuePair<HotkeyAction, string> pair in Settings.DefaultHotkeys()) boxes[pair.Key].Text = pair.Value;
            };
            Button save = MakeButton("Salvar", 214, scale);
            save.Click += delegate { SaveAndClose(); };
            Button cancel = MakeButton("Cancelar", 313, scale);
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
        }

        private Button MakeButton(string text, int x, float scale)
        {
            Button button = new Button();
            button.Text = text;
            button.SetBounds((int)(x * scale), (int)(326 * scale), (int)(95 * scale), (int)(28 * scale));
            Controls.Add(button);
            return button;
        }

        private void CaptureKeys(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Escape) return;
            e.SuppressKeyPress = true;
            TextBox box = (TextBox)sender;
            if ((e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back) && e.Modifiers == Keys.None)
            {
                box.Text = "";
                return;
            }
            if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey || e.KeyCode == Keys.Menu ||
                e.KeyCode == Keys.LWin || e.KeyCode == Keys.RWin) return;
            Hotkey hotkey = new Hotkey();
            hotkey.Key = e.KeyCode;
            if (e.Control) hotkey.Modifiers |= Native.MOD_CONTROL;
            if (e.Alt) hotkey.Modifiers |= Native.MOD_ALT;
            if (e.Shift) hotkey.Modifiers |= Native.MOD_SHIFT;
            Hotkey check;
            if (Hotkey.TryParse(hotkey.ToString(), out check)) box.Text = check.ToString();
        }

        private void SaveAndClose()
        {
            List<string> used = new List<string>();
            foreach (TextBox box in boxes.Values)
            {
                if (box.Text.Length == 0) continue;
                if (used.Contains(box.Text))
                {
                    MessageBox.Show(this, "Atalho repetido: " + box.Text, Text);
                    return;
                }
                used.Add(box.Text);
            }
            foreach (KeyValuePair<HotkeyAction, TextBox> pair in boxes) settings.Hotkeys[pair.Key] = pair.Value.Text;
            DialogResult = DialogResult.OK;
        }
    }
}
