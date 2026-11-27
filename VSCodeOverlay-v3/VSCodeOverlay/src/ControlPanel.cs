using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace VSCodeOverlay
{
    // Painel flutuante, independente do editor, mais o icone na bandeja.
    internal sealed class ControlPanel : Form
    {
        private readonly Settings settings;
        private readonly OverlayController controller;
        private readonly HotkeyManager hotkeys = new HotkeyManager();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly EventWaitHandle showSignal;
        private readonly EventWaitHandle quitSignal;
        private readonly Native.WinEventProc foregroundCallback; // referencia mantida viva
        private readonly IntPtr foregroundHook;
        private readonly float scale;

        private ComboBox windowList;
        private Button overlayButton;
        private Label opacityLabel;
        private TrackBar slider;
        private CheckBox separateBox;
        private Label backLabel;
        private TrackBar backSlider;
        private ComboBox mouseList;
        private MirrorEngine mirror;
        private MouseHook mouse;
        private RadioButton editMode;
        private RadioButton backgroundMode;
        private CheckBox topmostBox;
        private Label status;

        private bool syncing;
        private bool exiting;
        private DateTime saveAt = DateTime.MaxValue;

        public ControlPanel(Settings settings, OverlayController controller, EventWaitHandle showSignal, EventWaitHandle quitSignal)
        {
            this.settings = settings;
            this.controller = controller;
            this.showSignal = showSignal;
            this.quitSignal = quitSignal;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;

            BuildWindow();
            BuildTray();

            controller.Changed += delegate { SyncMirror(); UpdateUi(); ScheduleSave(); };
            hotkeys.Pressed += OnHotkey;
            foregroundCallback = delegate(IntPtr hook, uint type, IntPtr hWnd, int obj, int child, uint thread, uint time)
            {
                controller.NoteForeground(hWnd);
            };
            foregroundHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, foregroundCallback, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
            controller.NoteForeground(Native.GetForegroundWindow());
            timer.Interval = 250;
            timer.Tick += OnTick;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= (int)Native.WS_EX_TOPMOST;
                return p;
            }
        }

        public void Start()
        {
            IntPtr created = Handle; // necessario para BeginInvoke mesmo com o painel oculto
            mouse = new MouseHook(settings, delegate { return controller.Active; }, OnMouseClick);
            RefreshWindows();
            string recovery = controller.RecoverPending();
            if (settings.PanelVisible) Show();
            Report(recovery);
            RegisterHotkeys();
            if (!mouse.Installed) status.Text = "Não foi possível ativar o clique do mouse. Use os atalhos.";
            if (settings.AutoActivate && recovery == null && windowList.Items.Count > 0) EnsureActive();
            timer.Start();
        }

        private int S(int value) { return (int)Math.Round(value * scale); }

        private T Place<T>(T control, int x, int y, int width, int height) where T : Control
        {
            control.SetBounds(S(x), S(y), S(width), S(height));
            Controls.Add(control);
            return control;
        }

        private Button AddButton(string text, int x, int y, int width, int height, Action click)
        {
            Button button = Place(new Button(), x, y, width, height);
            button.Text = text;
            button.Click += delegate { click(); };
            return button;
        }

        private void BuildWindow()
        {
            Text = "VS Code Overlay";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(S(320), S(490));

            windowList = Place(new ComboBox(), 8, 9, 264, 24);
            windowList.DropDownStyle = ComboBoxStyle.DropDownList;
            windowList.DropDownWidth = S(500);
            windowList.DropDown += delegate { RefreshWindows(); };
            windowList.SelectionChangeCommitted += delegate
            {
                WindowInfo chosen = windowList.SelectedItem as WindowInfo;
                if (controller.Active && chosen != null) Report(controller.Activate(chosen.Handle));
            };
            AddButton("↻", 278, 8, 34, 26, RefreshWindows);

            overlayButton = AddButton("Ativar Overlay", 8, 40, 304, 30, ToggleOverlay);

            separateBox = Place(new CheckBox(), 10, 76, 300, 22);
            separateBox.Text = "Separar letras e fundo";
            separateBox.AutoCheck = false;
            separateBox.Click += delegate
            {
                bool enable = !settings.Separate;
                if (!enable || EnsureActive()) Report(controller.SetSeparate(enable));
            };

            opacityLabel = Place(new Label(), 8, 102, 304, 18);
            slider = AddSlider(120, settings.MinOpacity);
            slider.ValueChanged += delegate
            {
                if (syncing) return;
                if (settings.Separate) { controller.SetTextOpacity(slider.Value); Report(null); }
                else Report(controller.SetOpacity(slider.Value));
            };
            backLabel = Place(new Label(), 8, 154, 304, 18);
            backSlider = AddSlider(172, 0);
            backSlider.ValueChanged += delegate
            {
                if (syncing) return;
                controller.SetBackOpacity(backSlider.Value);
                Report(null);
            };

            AddPreset("Programar", 95, 100, 70, 8);
            AddPreset("Equilíbrio", 70, 90, 40, 85);
            AddPreset("Vídeo", 35, 75, 10, 162);
            AddPreset("Mínimo", 12, 30, 0, 239);

            editMode = Place(new RadioButton(), 8, 244, 150, 34);
            editMode.Text = "Modo edição";
            backgroundMode = Place(new RadioButton(), 162, 244, 150, 34);
            backgroundMode.Text = "Usar o fundo";
            foreach (RadioButton radio in new RadioButton[] { editMode, backgroundMode })
            {
                radio.Appearance = Appearance.Button;
                radio.TextAlign = ContentAlignment.MiddleCenter;
                radio.AutoCheck = false;
            }
            editMode.Click += delegate { SetMode(false); };
            backgroundMode.Click += delegate { SetMode(true); };

            topmostBox = Place(new CheckBox(), 10, 284, 300, 22);
            topmostBox.Text = "Sempre no topo";
            topmostBox.AutoCheck = false;
            topmostBox.Click += delegate { Report(controller.SetTopmost(!settings.Topmost)); };

            Label mouseLabel = Place(new Label(), 8, 316, 126, 20);
            mouseLabel.Text = "Alternar com o mouse:";
            mouseList = Place(new ComboBox(), 140, 312, 172, 24);
            mouseList.DropDownStyle = ComboBoxStyle.DropDownList;
            // Mesma ordem do enum MouseTrigger.
            mouseList.Items.AddRange(new object[] { "Desligado", "Botão do meio", "Botão lateral (voltar)",
                "Botão lateral (avançar)", "Ctrl + botão do meio", "Ctrl + Alt + clique" });
            mouseList.SelectedIndex = (int)settings.MouseToggle;
            mouseList.SelectionChangeCommitted += delegate
            {
                settings.MouseToggle = (MouseTrigger)mouseList.SelectedIndex;
                ScheduleSave();
                Report(null);
            };

            AddButton("Restaurar padrão", 8, 346, 150, 28, RestoreDefaults);
            AddButton("Salvar como padrão", 162, 346, 150, 28, delegate
            {
                settings.DefaultOpacity = settings.Opacity;
                settings.DefaultTextOpacity = settings.TextOpacity;
                settings.DefaultBackOpacity = settings.BackOpacity;
                ScheduleSave();
                status.Text = "Opacidades atuais salvas como padrão.";
            });
            AddButton("Atalhos…", 8, 378, 98, 28, EditHotkeys);
            AddButton("Ocultar painel", 111, 378, 98, 28, HidePanel);
            AddButton("Sair", 214, 378, 98, 28, ExitApp);
            status = Place(new Label(), 8, 414, 304, 70);

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Point wanted = new Point(settings.PanelX, settings.PanelY);
            bool visible = false;
            foreach (Screen screen in Screen.AllScreens)
                if (screen.WorkingArea.Contains(new Point(wanted.X + S(40), wanted.Y + S(10)))) visible = true;
            Location = visible ? wanted : new Point(area.Right - Width - S(12), area.Top + S(12));
            UpdateUi();
        }

        private TrackBar AddSlider(int y, int minimum)
        {
            TrackBar bar = Place(new TrackBar(), 4, y, 312, 30);
            bar.AutoSize = false;
            bar.TickStyle = TickStyle.None;
            bar.Maximum = 100;
            bar.Minimum = minimum;
            return bar;
        }

        private void AddPreset(string name, int whole, int text, int back, int x)
        {
            AddButton(name, x, 206, 73, 30, delegate
            {
                if (!EnsureActive()) return;
                if (settings.Separate) SetSeparateLevels(text, back);
                else Report(controller.SetOpacity(whole));
            });
        }

        private void SetSeparateLevels(int text, int back)
        {
            controller.SetTextOpacity(text);
            controller.SetBackOpacity(back);
            Report(null);
        }

        private void RestoreDefaults()
        {
            if (settings.Separate) SetSeparateLevels(settings.DefaultTextOpacity, settings.DefaultBackOpacity);
            else Report(controller.SetOpacity(settings.DefaultOpacity));
        }

        // Cria ou encerra a copia conforme o estado atual.
        private void SyncMirror()
        {
            bool wanted = controller.Active && settings.Separate;
            if (mirror != null && (!wanted || mirror.Target != controller.Target)) StopMirror();
            if (!wanted || mirror != null) return;
            controller.SetMirrorReady(false);
            MirrorEngine engine = new MirrorEngine(controller.Target, settings);
            mirror = engine;
            engine.Ready += delegate { Report(controller.SetMirrorReady(true)); };
            engine.Failed += delegate(string reason)
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (mirror != engine) return;
                    controller.SetSeparate(false);
                    ShowPanel(false);
                    status.Text = "Modo separado desligado: " + reason + ". Voltei à opacidade da janela inteira.";
                });
            };
            engine.Start();
            controller.MirrorHandle = engine.Handle;
        }

        private void StopMirror()
        {
            if (mirror == null) return;
            controller.SetMirrorReady(false); // devolve a visibilidade antes de remover a copia
            controller.MirrorHandle = IntPtr.Zero;
            MirrorEngine old = mirror;
            mirror = null;
            old.Dispose();
        }

        // Chamado de dentro do gancho do mouse: responde na hora e age depois.
        private void OnMouseClick(Point at)
        {
            BeginInvoke((MethodInvoker)delegate
            {
                if (!controller.Active) return;
                bool background = !controller.ClickThrough;
                Report(controller.SetClickThrough(background, at));
            });
        }

        private void BuildTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Mostrar painel", null, delegate { ShowPanel(true); });
            menu.Items.Add("Modo edição", null, delegate { SetMode(false); });
            menu.Items.Add("Usar o fundo", null, delegate { SetMode(true); });
            menu.Items.Add("Ativar/desativar Overlay", null, delegate { ToggleOverlay(); });
            menu.Items.Add("Atalhos…", null, delegate { EditHotkeys(); });
            menu.Items.Add("Abrir pasta de configurações", null, delegate
            {
                Directory.CreateDirectory(Settings.Folder);
                Process.Start("explorer.exe", "\"" + Settings.Folder + "\"");
            });
            menu.Items.Add("Sair (restaura o VS Code)", null, delegate { ExitApp(); });
            tray.Icon = SystemIcons.Application;
            tray.Text = "VS Code Overlay";
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowPanel(true); };
            tray.Visible = true;
        }

        private void RefreshWindows()
        {
            WindowInfo previous = windowList.SelectedItem as WindowInfo;
            IntPtr keep = controller.Active ? controller.Target : (previous != null ? previous.Handle : IntPtr.Zero);
            List<WindowInfo> found = controller.FindWindows();
            windowList.Items.Clear();
            int selected = 0;
            for (int i = 0; i < found.Count; i++)
            {
                windowList.Items.Add(found[i]);
                if (found[i].Handle == keep) selected = i;
            }
            if (found.Count > 0) windowList.SelectedIndex = selected;
        }

        private bool EnsureActive()
        {
            if (controller.Active) return true;
            WindowInfo chosen = windowList.SelectedItem as WindowInfo;
            if (chosen == null || !Native.IsWindow(chosen.Handle))
            {
                RefreshWindows();
                chosen = windowList.SelectedItem as WindowInfo;
            }
            if (chosen == null)
            {
                Report("Nenhuma janela do VS Code encontrada. Abra o VS Code e tente de novo.");
                return false;
            }
            string error = controller.Activate(chosen.Handle);
            Report(error);
            return error == null;
        }

        private void ToggleOverlay()
        {
            if (controller.Active) Report(controller.Deactivate());
            else EnsureActive();
        }

        private void SetMode(bool background)
        {
            if (!EnsureActive()) return;
            // Nunca deixa o usuario sem uma forma obvia de voltar.
            if (background && !hotkeys.IsRegistered(HotkeyAction.ToggleMode)) ShowPanel(false);
            Report(controller.SetClickThrough(background));
        }

        private void OnHotkey(HotkeyAction action)
        {
            switch (action)
            {
                case HotkeyAction.IncreaseOpacity:
                    ChangeMain(settings.Step);
                    break;
                case HotkeyAction.DecreaseOpacity:
                    ChangeMain(-settings.Step);
                    break;
                case HotkeyAction.IncreaseBackground:
                    ChangeBackground(settings.Step);
                    break;
                case HotkeyAction.DecreaseBackground:
                    ChangeBackground(-settings.Step);
                    break;
                case HotkeyAction.ToggleMode:
                    SetMode(!controller.ClickThrough);
                    break;
                case HotkeyAction.ToggleTopmost:
                    Report(controller.SetTopmost(!settings.Topmost));
                    break;
                case HotkeyAction.DefaultOpacity:
                    if (EnsureActive()) RestoreDefaults();
                    break;
                case HotkeyAction.TogglePanel:
                    if (Visible) HidePanel(); else ShowPanel(false);
                    break;
                case HotkeyAction.ToggleOverlay:
                    ToggleOverlay();
                    break;
            }
        }

        // Letras no modo separado; janela inteira no modo simples.
        private void ChangeMain(int delta)
        {
            if (!EnsureActive()) return;
            if (settings.Separate) { controller.SetTextOpacity(settings.TextOpacity + delta); Report(null); }
            else Report(controller.SetOpacity(settings.Opacity + delta));
        }

        private void ChangeBackground(int delta)
        {
            if (!EnsureActive()) return;
            if (settings.Separate) { controller.SetBackOpacity(settings.BackOpacity + delta); Report(null); }
            else Report("Marque \"Separar letras e fundo\" para ajustar o fundo.");
        }

        private void RegisterHotkeys()
        {
            List<string> failures = hotkeys.Register(settings);
            if (failures.Count == 0) return;
            ShowPanel(false);
            status.Text = "Atalhos não registrados: " + string.Join(", ", failures.ToArray()) + ". Troque em \"Atalhos…\".";
        }

        private void EditHotkeys()
        {
            // Libera os atalhos para que a caixa de dialogo consiga captura-los.
            hotkeys.UnregisterAll();
            using (HotkeyDialog dialog = new HotkeyDialog(settings, scale))
            {
                if (dialog.ShowDialog() == DialogResult.OK) ScheduleSave();
            }
            UpdateUi();
            RegisterHotkeys();
        }

        private void Report(string error)
        {
            if (error == null)
            {
                string toggle = settings.Hotkeys[HotkeyAction.ToggleMode];
                if (!controller.Active) status.Text = "Overlay desativado. O VS Code está como antes.";
                else
                {
                    if (settings.MouseToggle != MouseTrigger.None) toggle += " ou " + mouseList.Items[(int)settings.MouseToggle];
                    status.Text = controller.ClickThrough
                        ? "Cliques atravessam o VS Code. Para voltar a editar: " + toggle + "."
                        : "Modo edição. Para usar o programa de trás: " + toggle + ".";
                }
                return;
            }
            status.Text = error;
            if (!Visible) tray.ShowBalloonTip(4000, "VS Code Overlay", error, ToolTipIcon.Warning);
        }

        private void UpdateUi()
        {
            syncing = true;
            overlayButton.Text = controller.Active ? "Desativar Overlay" : "Ativar Overlay";
            bool separate = settings.Separate;
            separateBox.Checked = separate;
            int main = separate ? settings.TextOpacity : settings.Opacity;
            slider.Value = Math.Max(slider.Minimum, Math.Min(slider.Maximum, main));
            opacityLabel.Text = (separate ? "Letras do código: " : "VS Code (janela inteira): ") + main + "%";
            backSlider.Value = settings.BackOpacity;
            backSlider.Enabled = separate;
            backLabel.Text = separate ? "Fundo do VS Code: " + settings.BackOpacity + "%" : "Fundo do VS Code (marque a opção acima)";
            backLabel.Enabled = separate;
            editMode.Checked = controller.Active && !controller.ClickThrough;
            backgroundMode.Checked = controller.Active && controller.ClickThrough;
            topmostBox.Checked = controller.Active ? controller.EffectiveTopmost : settings.Topmost;
            topmostBox.Text = controller.ClickThrough || separate ? "Sempre no topo (obrigatório neste modo)" : "Sempre no topo";
            syncing = false;
        }

        private void ShowPanel(bool focus)
        {
            if (!Visible) Show();
            Native.SetTopmost(Handle, true);
            if (focus) Activate();
            settings.PanelVisible = true;
            ScheduleSave();
        }

        private void HidePanel()
        {
            Hide();
            settings.PanelVisible = false;
            ScheduleSave();
            if (!hotkeys.IsRegistered(HotkeyAction.TogglePanel))
                tray.ShowBalloonTip(4000, "VS Code Overlay", "Painel oculto. Clique duas vezes no ícone da bandeja para reabrir.", ToolTipIcon.Info);
        }

        private void ScheduleSave() { saveAt = DateTime.UtcNow.AddSeconds(1); }

        private void OnTick(object sender, EventArgs e)
        {
            if (quitSignal.WaitOne(0)) { ExitApp(); return; }
            if (showSignal.WaitOne(0)) ShowPanel(true);
            string message = controller.Tick();
            if (message != null) Report(message);
            // Mantem o painel acima do VS Code e da copia.
            if (Visible && controller.Active && (Native.IsAbove(controller.Target, Handle)
                    || (mirror != null && Native.IsAbove(mirror.Handle, Handle))))
                Native.SetTopmost(Handle, true);
            if (DateTime.UtcNow >= saveAt) { saveAt = DateTime.MaxValue; settings.Save(); }
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (Visible && WindowState == FormWindowState.Normal && settings != null)
            {
                settings.PanelX = Left;
                settings.PanelY = Top;
                ScheduleSave();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; // o "X" apenas oculta; para encerrar use "Sair"
                HidePanel();
            }
            else if (!exiting)
            {
                controller.Deactivate();
                StopMirror();
                settings.Save();
            }
            base.OnFormClosing(e);
        }

        private void ExitApp()
        {
            string error = controller.Deactivate();
            if (error != null && MessageBox.Show(error + "\n\nSair mesmo assim? Use Restaurar.cmd depois.",
                    "VS Code Overlay", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            exiting = true;
            timer.Stop();
            StopMirror();
            if (mouse != null) mouse.Dispose();
            settings.Save();
            if (foregroundHook != IntPtr.Zero) Native.UnhookWinEvent(foregroundHook);
            hotkeys.Dispose();
            tray.Visible = false;
            tray.Dispose();
            Application.ExitThread();
        }
    }
}
