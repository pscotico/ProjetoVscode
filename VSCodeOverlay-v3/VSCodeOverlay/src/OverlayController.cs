using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace VSCodeOverlay
{
    internal sealed class WindowInfo
    {
        public IntPtr Handle;
        public string Title;
        public override string ToString() { return Title; }
    }

    // Estado da janela ANTES do Overlay. Gravado em disco para permitir
    // recuperacao mesmo se o programa for encerrado a forca.
    internal sealed class OriginalState
    {
        public IntPtr Handle;
        public int ProcessId;
        public long ExStyle;
        public bool HasAttributes;
        public uint ColorKey;
        public byte Alpha;
        public uint Flags;

        public static OriginalState Capture(IntPtr hWnd)
        {
            OriginalState s = new OriginalState();
            s.Handle = hWnd;
            s.ProcessId = Native.ProcessId(hWnd);
            s.ExStyle = Native.GetExStyle(hWnd);
            if ((s.ExStyle & Native.WS_EX_LAYERED) != 0)
                s.HasAttributes = Native.GetLayeredWindowAttributes(hWnd, out s.ColorKey, out s.Alpha, out s.Flags);
            return s;
        }

        public void Save(string path)
        {
            Settings.WriteAtomic(path, string.Join(Environment.NewLine, new string[] {
                "Handle=" + Handle.ToInt64(), "ProcessId=" + ProcessId, "ExStyle=" + ExStyle,
                "HasAttributes=" + HasAttributes, "ColorKey=" + ColorKey, "Alpha=" + Alpha, "Flags=" + Flags }));
        }

        public static OriginalState Load(string path)
        {
            Dictionary<string, string> p = Settings.ReadPairs(path);
            OriginalState s = new OriginalState();
            s.Handle = new IntPtr(long.Parse(p["Handle"]));
            s.ProcessId = int.Parse(p["ProcessId"]);
            s.ExStyle = long.Parse(p["ExStyle"]);
            s.HasAttributes = bool.Parse(p["HasAttributes"]);
            s.ColorKey = uint.Parse(p["ColorKey"]);
            s.Alpha = byte.Parse(p["Alpha"]);
            s.Flags = uint.Parse(p["Flags"]);
            return s;
        }
    }

    // Aplica transparencia, click-through e "sempre no topo" na janela real do VS Code.
    // Nao injeta codigo nem altera arquivos: so muda atributos da janela.
    internal sealed class OverlayController
    {
        private const long ChangedBits = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT;
        private const string Refused = "O Windows recusou a alteração. Se o VS Code estiver aberto como administrador, execute o Overlay como administrador também.";
        private const string Hung = "O VS Code não está respondendo. Aguarde e tente de novo.";

        private readonly Settings settings;
        private readonly string statePath;
        private readonly int ownProcessId = Process.GetCurrentProcess().Id;
        private IntPtr target = IntPtr.Zero;
        private IntPtr lastBackground = IntPtr.Zero;
        private OriginalState original;
        private bool clickThrough;

        private bool mirrorReady;

        public bool ManageFocus = true;
        public IntPtr MirrorHandle = IntPtr.Zero;
        public event EventHandler Changed;

        public OverlayController(Settings settings, string statePath)
        {
            this.settings = settings;
            this.statePath = statePath;
        }

        public bool Active { get { return target != IntPtr.Zero; } }
        public bool ClickThrough { get { return clickThrough; } }
        public IntPtr Target { get { return target; } }
        // Obrigatorio no modo fundo (o codigo sumiria no primeiro clique) e no modo
        // separado (a copia ficaria por cima de janelas que estao na frente do VS Code).
        public bool EffectiveTopmost { get { return settings.Topmost || clickThrough || settings.Separate; } }

        // O VS Code so fica quase invisivel (alfa 1, ainda clicavel) depois que
        // a copia com opacidade separada ja esta na tela.
        private byte TargetAlpha
        {
            get { return settings.Separate && mirrorReady ? (byte)1 : AlphaFromPercent(settings.Opacity); }
        }

        public string SetMirrorReady(bool ready)
        {
            mirrorReady = ready;
            return Apply();
        }

        public string SetSeparate(bool enabled)
        {
            settings.Separate = enabled;
            if (!enabled) mirrorReady = false;
            string error = Apply();
            OnChanged();
            return error;
        }

        public void SetTextOpacity(int percent)
        {
            settings.TextOpacity = Math.Max(settings.MinOpacity, Math.Min(100, percent));
            OnChanged();
        }

        public void SetBackOpacity(int percent)
        {
            settings.BackOpacity = Math.Max(0, Math.Min(100, percent));
            OnChanged();
        }

        public static byte AlphaFromPercent(int percent)
        {
            int alpha = (int)Math.Round(percent * 255 / 100.0);
            // Nunca 255: com 254, Chrome/Edge/Firefox nao se consideram "cobertos"
            // e continuam desenhando o video atras do VS Code.
            return (byte)Math.Max(1, Math.Min(254, alpha));
        }

        // Janelas do VS Code abertas, da mais recente (topo) para a mais antiga.
        public List<WindowInfo> FindWindows()
        {
            List<WindowInfo> found = new List<WindowInfo>();
            List<string> names = new List<string>();
            foreach (string n in settings.ProcessNames.Split(';')) names.Add(n.Trim().ToLowerInvariant());

            Native.EnumWindows(delegate(IntPtr hWnd, IntPtr unused)
            {
                if (!Native.IsWindowVisible(hWnd) || Native.IsCloaked(hWnd)) return true;
                if (Native.GetWindow(hWnd, Native.GW_OWNER) != IntPtr.Zero) return true;
                if (!Native.ClassName(hWnd).StartsWith("Chrome_WidgetWin_")) return true;
                string title = Native.Title(hWnd);
                if (title.Length == 0) return true;
                try
                {
                    using (Process process = Process.GetProcessById(Native.ProcessId(hWnd)))
                    {
                        if (!names.Contains(process.ProcessName.ToLowerInvariant())) return true;
                    }
                }
                catch (ArgumentException) { return true; }
                catch (InvalidOperationException) { return true; }
                WindowInfo info = new WindowInfo();
                info.Handle = hWnd;
                info.Title = title;
                found.Add(info);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public string Activate(IntPtr hWnd)
        {
            if (Active)
            {
                if (hWnd == target) return Apply();
                string restoreError = Deactivate();
                if (restoreError != null) return restoreError;
            }
            string pending = RecoverPending();
            if (pending != null) return pending;
            if (!Native.IsWindow(hWnd)) return "Essa janela não existe mais. Atualize a lista.";
            if (Native.IsHungAppWindow(hWnd)) return Hung;

            original = OriginalState.Capture(hWnd);
            try { original.Save(statePath); }
            catch (IOException e) { return "Não foi possível salvar o estado de recuperação: " + e.Message; }
            catch (UnauthorizedAccessException e) { return "Não foi possível salvar o estado de recuperação: " + e.Message; }

            target = hWnd;
            clickThrough = false;
            mirrorReady = false;
            string error = Apply();
            if (error != null)
            {
                if (Restore(original) == null) DeleteState();
                target = IntPtr.Zero;
            }
            else if (ManageFocus) FocusTarget();
            OnChanged();
            return error;
        }

        public string Deactivate()
        {
            if (!Active) return null;
            string error = Restore(original);
            if (error != null) return error;
            DeleteState();
            target = IntPtr.Zero;
            clickThrough = false;
            mirrorReady = false;
            OnChanged();
            return null;
        }

        // Desfaz o que uma execucao anterior (encerrada sem restaurar) tenha deixado.
        public string RecoverPending()
        {
            if (Active || !File.Exists(statePath)) return null;
            OriginalState state;
            try { state = OriginalState.Load(statePath); }
            catch (Exception) { DeleteState(); return null; }
            string error = Restore(state);
            if (error == null) DeleteState();
            return error;
        }

        public string SetOpacity(int percent)
        {
            settings.Opacity = Math.Max(settings.MinOpacity, Math.Min(100, percent));
            string error = Apply();
            OnChanged();
            return error;
        }

        public string SetClickThrough(bool enabled)
        {
            return SetClickThrough(enabled, null);
        }

        // "at": ponto clicado; no modo fundo, a janela sob ele recebe o foco.
        public string SetClickThrough(bool enabled, Point? at)
        {
            if (!Active) return "Ative o Overlay primeiro.";
            bool previous = clickThrough;
            clickThrough = enabled;
            string error = Apply();
            if (error != null)
            {
                clickThrough = previous;
                Apply();
            }
            else
            {
                if (Native.IsIconic(target))
                    Native.ShowWindowAsync(target, enabled ? Native.SW_SHOWNOACTIVATE : Native.SW_RESTORE);
                if (ManageFocus)
                {
                    if (enabled) FocusBackground(at);
                    else FocusTarget();
                }
            }
            OnChanged();
            return error;
        }

        public string SetTopmost(bool enabled)
        {
            if (!enabled && (clickThrough || settings.Separate))
            {
                OnChanged();
                return "No modo fundo e no modo separado o VS Code fica sempre no topo.";
            }
            settings.Topmost = enabled;
            string error = Apply();
            OnChanged();
            return error;
        }

        // Chamado periodicamente: reaplica o que o VS Code ou o Windows tenham desfeito.
        public string Tick()
        {
            if (!Active) return null;
            if (!Native.IsWindow(target))
            {
                target = IntPtr.Zero;
                clickThrough = false;
                mirrorReady = false;
                DeleteState();
                OnChanged();
                return "A janela do VS Code foi fechada. Overlay desativado.";
            }
            if (Native.IsHungAppWindow(target)) return null;

            long style = Native.GetExStyle(target);
            uint key, flags;
            byte alpha;
            bool drift = (style & Native.WS_EX_LAYERED) == 0
                || ((style & Native.WS_EX_TRANSPARENT) != 0) != clickThrough
                || ((style & Native.WS_EX_TOPMOST) != 0) != EffectiveTopmost
                || !Native.GetLayeredWindowAttributes(target, out key, out alpha, out flags)
                || alpha != TargetAlpha;
            if (drift) return Apply();

            // Outro programa em tela cheia tambem marcado como "no topo" passou na frente.
            IntPtr front = Native.GetForegroundWindow();
            if (EffectiveTopmost && front != IntPtr.Zero && front != target
                && Native.ProcessId(front) != ownProcessId
                && (Native.GetExStyle(front) & Native.WS_EX_TOPMOST) != 0
                && !Native.IsShellWindow(front) && Native.CoversScreen(front)
                && Native.IsAbove(front, MirrorHandle != IntPtr.Zero ? MirrorHandle : target))
            {
                Native.SetTopmost(target, true);
                if (MirrorHandle != IntPtr.Zero) Native.SetTopmost(MirrorHandle, true);
            }
            return null;
        }

        public void NoteForeground(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || Native.IsShellWindow(hWnd)) return;
            int pid = Native.ProcessId(hWnd);
            if (pid == ownProcessId || (Active && pid == original.ProcessId)) return;
            lastBackground = hWnd;
        }

        private string Apply()
        {
            if (!Active || !Native.IsWindow(target)) return null;
            if (Native.IsHungAppWindow(target)) return Hung;

            long style = Native.GetExStyle(target);
            long wanted = (style | Native.WS_EX_LAYERED) & ~Native.WS_EX_TRANSPARENT;
            if (clickThrough) wanted |= Native.WS_EX_TRANSPARENT;
            if (wanted != style)
            {
                Native.SetExStyle(target, wanted);
                if ((Native.GetExStyle(target) & ChangedBits) != (wanted & ChangedBits)) return Refused;
            }
            if (!Native.SetLayeredWindowAttributes(target, 0, TargetAlpha, Native.LWA_ALPHA))
                return Refused + " (erro " + Marshal.GetLastWin32Error() + ")";
            if (((Native.GetExStyle(target) & Native.WS_EX_TOPMOST) != 0) != EffectiveTopmost)
                Native.SetTopmost(target, EffectiveTopmost);
            return null;
        }

        private static string Restore(OriginalState s)
        {
            // O Windows pode reutilizar identificadores: confere tambem o processo.
            if (!Native.IsWindow(s.Handle) || Native.ProcessId(s.Handle) != s.ProcessId) return null;
            if (Native.IsHungAppWindow(s.Handle)) return Hung;

            long style = Native.GetExStyle(s.Handle);
            bool wasLayered = (s.ExStyle & Native.WS_EX_LAYERED) != 0;
            if (wasLayered && s.HasAttributes)
                Native.SetLayeredWindowAttributes(s.Handle, s.ColorKey, s.Alpha, s.Flags);
            else if (!wasLayered && (style & Native.WS_EX_LAYERED) != 0)
                Native.SetLayeredWindowAttributes(s.Handle, 0, 255, Native.LWA_ALPHA);

            long wanted = (style & ~ChangedBits) | (s.ExStyle & ChangedBits);
            if (wanted != style) Native.SetExStyle(s.Handle, wanted);
            if ((Native.GetExStyle(s.Handle) & ChangedBits) != (s.ExStyle & ChangedBits)) return Refused;

            Native.SetTopmost(s.Handle, (s.ExStyle & Native.WS_EX_TOPMOST) != 0);
            Native.RedrawWindow(s.Handle, IntPtr.Zero, IntPtr.Zero,
                Native.RDW_ERASE | Native.RDW_INVALIDATE | Native.RDW_FRAME | Native.RDW_ALLCHILDREN);
            return null;
        }

        private void FocusTarget()
        {
            if (Native.IsIconic(target)) Native.ShowWindowAsync(target, Native.SW_RESTORE);
            Native.Focus(target);
        }

        // Entrega o teclado ao programa de tras (ex.: barra de espaco pausa o video).
        private void FocusBackground(Point? at)
        {
            IntPtr chosen = IntPtr.Zero;
            if (at.HasValue)
            {
                Native.POINT point = new Native.POINT();
                point.X = at.Value.X;
                point.Y = at.Value.Y;
                IntPtr under = Native.GetAncestor(Native.WindowFromPoint(point), Native.GA_ROOT);
                if (IsBackgroundCandidate(under)) chosen = under;
            }
            if (chosen == IntPtr.Zero && IsBackgroundCandidate(lastBackground)) chosen = lastBackground;
            if (chosen == IntPtr.Zero)
            {
                Native.EnumWindows(delegate(IntPtr hWnd, IntPtr unused)
                {
                    if (!IsBackgroundCandidate(hWnd)) return true;
                    chosen = hWnd;
                    return false;
                }, IntPtr.Zero);
            }
            if (chosen != IntPtr.Zero) Native.Focus(chosen);
        }

        private bool IsBackgroundCandidate(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !Native.IsWindow(hWnd) || !Native.IsWindowVisible(hWnd)) return false;
            if (Native.IsIconic(hWnd) || Native.IsCloaked(hWnd) || Native.IsShellWindow(hWnd)) return false;
            int pid = Native.ProcessId(hWnd);
            if (pid == ownProcessId || pid == original.ProcessId) return false;
            if ((Native.GetExStyle(hWnd) & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
            if (Native.Title(hWnd).Length == 0) return false;
            Native.RECT a, b;
            if (!Native.GetWindowRect(hWnd, out a) || !Native.GetWindowRect(target, out b)) return false;
            return Rectangle.FromLTRB(a.Left, a.Top, a.Right, a.Bottom)
                .IntersectsWith(Rectangle.FromLTRB(b.Left, b.Top, b.Right, b.Bottom));
        }

        private void DeleteState()
        {
            try { File.Delete(statePath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void OnChanged()
        {
            if (Changed != null) Changed(this, EventArgs.Empty);
        }
    }
}
