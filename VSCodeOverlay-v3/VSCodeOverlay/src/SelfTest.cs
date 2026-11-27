using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace VSCodeOverlay
{
    // "Testar.cmd": confere no Windows real o que a API fez de fato.
    internal static class SelfTest
    {
        private static readonly StringBuilder report = new StringBuilder();
        private static int passed;
        private static int failed;

        public static void Run()
        {
            report.AppendLine("VS Code Overlay - autoteste " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            report.AppendLine("Windows: " + Environment.OSVersion.VersionString);
            try
            {
                TestOwnWindows();
                TestHotkeys();
                TestVsCode();
            }
            catch (Exception e)
            {
                Check("Execução sem exceções: " + e, false);
            }
            report.AppendLine();
            report.AppendLine("Resultado: " + passed + " OK, " + failed + " FALHA(S).");

            string path = Path.Combine(Application.StartupPath, "relatorio-teste.txt");
            try { File.WriteAllText(path, report.ToString(), Encoding.UTF8); }
            catch (Exception)
            {
                path = Path.Combine(Path.GetTempPath(), "relatorio-teste.txt");
                File.WriteAllText(path, report.ToString(), Encoding.UTF8);
            }
            Process.Start("notepad.exe", "\"" + path + "\"");
        }

        private static void Check(string name, bool ok)
        {
            if (ok) passed++; else failed++;
            report.AppendLine((ok ? "[OK]    " : "[FALHA] ") + name);
        }

        private static void Pump()
        {
            for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(20); }
        }

        private static bool Has(IntPtr hWnd, long bit) { return (Native.GetExStyle(hWnd) & bit) != 0; }

        private static int Alpha(IntPtr hWnd)
        {
            uint key, flags;
            byte alpha;
            return Native.GetLayeredWindowAttributes(hWnd, out key, out alpha, out flags) ? alpha : -1;
        }

        private static IntPtr RootAt(Point p)
        {
            Native.POINT point = new Native.POINT();
            point.X = p.X;
            point.Y = p.Y;
            return Native.GetAncestor(Native.WindowFromPoint(point), Native.GA_ROOT);
        }

        private static Form TestForm(string title, Color color)
        {
            Form form = new Form();
            form.Text = title;
            form.BackColor = color;
            form.StartPosition = FormStartPosition.Manual;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            form.Bounds = new Rectangle(area.Left + 80, area.Top + 80, 500, 350);
            return form;
        }

        private static void TestOwnWindows()
        {
            report.AppendLine();
            report.AppendLine("== Mecanismos (janelas de teste) ==");
            string state = Path.Combine(Path.GetTempPath(), "vscodeoverlay-teste.ini");
            Settings settings = new Settings();
            using (Form bottom = TestForm("fundo", Color.SteelBlue))
            using (Form top = TestForm("frente", Color.Black))
            {
                bottom.TopMost = true;
                bottom.Show();
                top.Show();
                Pump();
                IntPtr hWnd = top.Handle;
                long before = Native.GetExStyle(hWnd) & (Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST);
                Point center = new Point(top.Left + top.Width / 2, top.Top + top.Height / 2);
                OverlayController c = new OverlayController(settings, state);
                c.ManageFocus = false;

                Check("Ativar o Overlay", c.Activate(hWnd) == null);
                c.SetOpacity(50); Pump();
                Check("Janela em modo layered", Has(hWnd, Native.WS_EX_LAYERED));
                Check("Opacidade 50% aplicada", Alpha(hWnd) == OverlayController.AlphaFromPercent(50));
                c.SetOpacity(100); Pump();
                Check("100% limitado a alfa 254", Alpha(hWnd) == 254);
                Check("Sempre no topo ligado", Has(hWnd, Native.WS_EX_TOPMOST));
                Check("Modo edição: o ponto central pertence à janela da frente", RootAt(center) == hWnd);
                c.SetClickThrough(true); Pump();
                Check("Click-through: estilo aplicado", Has(hWnd, Native.WS_EX_TRANSPARENT));
                Check("Click-through: o ponto central passa para a janela de trás", RootAt(center) == bottom.Handle);
                c.SetTopmost(false); Pump();
                Check("Modo fundo mantém o topo", Has(hWnd, Native.WS_EX_TOPMOST));
                c.SetClickThrough(false); Pump();
                Check("Volta ao modo edição", !Has(hWnd, Native.WS_EX_TRANSPARENT) && RootAt(center) == hWnd);
                c.SetTopmost(false); Pump();
                Check("Sempre no topo desligado", !Has(hWnd, Native.WS_EX_TOPMOST));
                Check("Desativar", c.Deactivate() == null);
                Pump();
                long mask = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST;
                Check("Estado original restaurado", (Native.GetExStyle(hWnd) & mask) == before);

                // Simula encerramento forcado: um novo controlador recupera pelo arquivo.
                c.Activate(hWnd);
                c.SetClickThrough(true); Pump();
                OverlayController second = new OverlayController(new Settings(), state);
                Check("Recuperação após encerramento forçado", second.RecoverPending() == null);
                Pump();
                Check("Estado original após recuperação", (Native.GetExStyle(hWnd) & mask) == before);
            }
        }

        private static void TestHotkeys()
        {
            report.AppendLine();
            report.AppendLine("== Atalhos globais ==");
            using (HotkeyManager manager = new HotkeyManager())
            {
                List<string> failures = manager.Register(Settings.Load());
                Check("Registro dos atalhos configurados " + string.Join(", ", failures.ToArray()), failures.Count == 0);
            }
        }

        private static void TestSeparate(OverlayController c, Settings settings, IntPtr hWnd)
        {
            if (Native.IsIconic(hWnd))
            {
                report.AppendLine("[PULADO] Modo separado: o VS Code está minimizado.");
                return;
            }
            bool ready = false;
            string failure = null;
            c.SetSeparate(true);
            using (MirrorEngine mirror = new MirrorEngine(hWnd, settings))
            {
                mirror.Ready += delegate { ready = true; c.SetMirrorReady(true); };
                mirror.Failed += delegate(string reason) { failure = reason; };
                mirror.Start();
                for (int i = 0; i < 12 && !ready && failure == null; i++) Pump();
                Check("Modo separado: primeira imagem exibida " + failure, ready);
                if (ready)
                {
                    Pump();
                    Check("Modo separado: VS Code quase invisível (alfa 1)", Alpha(hWnd) == 1);
                    int before = mirror.ValidFrames;
                    for (int i = 0; i < 15 && failure == null; i++) Pump();
                    Check("Modo separado: captura continua funcionando " + failure,
                        failure == null && mirror.ValidFrames > before);
                }
                c.SetSeparate(false);
                Pump();
            }
        }

        private static void TestVsCode()
        {
            report.AppendLine();
            report.AppendLine("== Janela real do VS Code ==");
            Settings settings = Settings.Load();
            settings.Separate = false;
            OverlayController c = new OverlayController(settings, Settings.StatePath);
            c.ManageFocus = false;
            List<WindowInfo> windows = c.FindWindows();
            if (windows.Count == 0)
            {
                report.AppendLine("[PULADO] Abra o VS Code (não minimizado) e rode o teste novamente.");
                return;
            }
            IntPtr hWnd = windows[0].Handle;
            report.AppendLine("Janela: " + windows[0].Title);
            long mask = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST;
            string pending = c.RecoverPending();
            Check("Sem estado pendente " + pending, pending == null);
            long before = Native.GetExStyle(hWnd) & mask;
            string error = c.Activate(hWnd);
            Check("Ativar no VS Code " + error, error == null);
            if (error != null) return;
            try
            {
                c.SetOpacity(60); Pump();
                Check("VS Code: opacidade 60%", Alpha(hWnd) == OverlayController.AlphaFromPercent(60));
                c.SetClickThrough(true); Pump();
                Check("VS Code: click-through aplicado", Has(hWnd, Native.WS_EX_TRANSPARENT));
                Check("VS Code: sempre no topo", Has(hWnd, Native.WS_EX_TOPMOST));
                c.SetClickThrough(false); Pump();
                TestSeparate(c, settings, hWnd);
            }
            finally
            {
                Check("VS Code: desativar", c.Deactivate() == null);
                Pump();
            }
            Check("VS Code: estado original restaurado", (Native.GetExStyle(hWnd) & mask) == before);
        }
    }
}
