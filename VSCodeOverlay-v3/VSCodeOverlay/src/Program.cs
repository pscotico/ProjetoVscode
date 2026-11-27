using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace VSCodeOverlay
{
    internal static class Program
    {
        private const string MutexName = "Local\\VSCodeOverlay.Instance";
        private const string ShowName = "Local\\VSCodeOverlay.Show";
        private const string QuitName = "Local\\VSCodeOverlay.Quit";

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string command = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            try
            {
                using (Mutex mutex = new Mutex(false, MutexName))
                {
                    if (command == "--restore") { Restore(mutex); return; }
                    if (!Acquire(mutex, 0))
                    {
                        if (command == "--selftest") Info("Feche o Overlay (botão Sair) antes de rodar o teste.");
                        else Signal(ShowName);
                        return;
                    }
                    try
                    {
                        if (command == "--selftest") SelfTest.Run();
                        else RunApp();
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (UnauthorizedAccessException)
            {
                Info("Já existe um Overlay rodando como administrador. Feche-o pelo ícone da bandeja.");
            }
        }

        private static void RunApp()
        {
            Settings settings = Settings.Load();
            OverlayController controller = new OverlayController(settings, Settings.StatePath);

            // Qualquer erro inesperado devolve o VS Code ao normal antes de encerrar.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                controller.Deactivate();
                try
                {
                    Directory.CreateDirectory(Settings.Folder);
                    File.AppendAllText(Path.Combine(Settings.Folder, "erro.log"), DateTime.Now + " " + e.Exception + Environment.NewLine);
                }
                catch (IOException) { }
                Info("Erro inesperado; o VS Code foi restaurado.\n\n" + e.Exception.Message);
                Environment.Exit(1);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate { controller.Deactivate(); };

            using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName))
            using (EventWaitHandle quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitName))
            {
                show.Reset();
                quit.Reset();
                ControlPanel panel = new ControlPanel(settings, controller, show, quit);
                panel.Start();
                Application.Run(new ApplicationContext());
            }
        }

        private static void Restore(Mutex mutex)
        {
            Signal(QuitName);
            bool owned = Acquire(mutex, 4000);
            try
            {
                string error = new OverlayController(Settings.Load(), Settings.StatePath).RecoverPending();
                if (error != null) Info(error);
                else if (owned) Info("VS Code restaurado.");
                else Info("A janela foi restaurada, mas o Overlay ainda está aberto. Encerre VSCodeOverlay.exe no Gerenciador de Tarefas e rode Restaurar.cmd de novo.");
            }
            finally { if (owned) mutex.ReleaseMutex(); }
        }

        private static bool Acquire(Mutex mutex, int milliseconds)
        {
            try { return mutex.WaitOne(milliseconds); }
            catch (AbandonedMutexException) { return true; }
        }

        private static void Signal(string name)
        {
            try
            {
                using (EventWaitHandle handle = EventWaitHandle.OpenExisting(name)) handle.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
        }

        private static void Info(string text)
        {
            MessageBox.Show(text, "VS Code Overlay");
        }
    }
}
