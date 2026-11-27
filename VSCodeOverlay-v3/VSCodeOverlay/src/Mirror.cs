using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace VSCodeOverlay
{
    // Janela que exibe a copia do VS Code. Nunca recebe cliques nem foco.
    internal sealed class MirrorWindow : Form
    {
        public MirrorWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            SetBounds(0, 0, 1, 1);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= (int)(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST
                    | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
                return p;
            }
        }
    }

    // Bitmap de 32 bits compartilhado entre a captura e a exibicao.
    internal sealed class Surface : IDisposable
    {
        public readonly int Width;
        public readonly int Height;
        public readonly IntPtr Dc;
        public readonly IntPtr Bits;
        private readonly IntPtr bitmap;
        private readonly IntPtr previous;

        public Surface(int width, int height)
        {
            Width = width;
            Height = height;
            Native.BITMAPINFOHEADER header = new Native.BITMAPINFOHEADER();
            header.biSize = 40;
            header.biWidth = width;
            header.biHeight = -height; // negativo: primeira linha no topo
            header.biPlanes = 1;
            header.biBitCount = 32;
            Dc = Native.CreateCompatibleDC(IntPtr.Zero);
            bitmap = Native.CreateDIBSection(Dc, ref header, 0, out Bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero)
            {
                Native.DeleteDC(Dc);
                throw new InvalidOperationException("sem memória para a imagem");
            }
            previous = Native.SelectObject(Dc, bitmap);
        }

        public void Dispose()
        {
            Native.SelectObject(Dc, previous);
            Native.DeleteObject(bitmap);
            Native.DeleteDC(Dc);
        }
    }

    // Opacidade separada: o VS Code real fica quase invisivel (continua recebendo
    // cliques e teclado) e esta classe desenha uma copia dele em que pixels
    // parecidos com a cor de fundo usam uma opacidade e os demais (letras) outra.
    internal sealed class MirrorEngine : IDisposable
    {
        private const int FailureLimit = 40;
        private const int FullTextDistance = 70;
        private const int BackgroundDistance = 16;

        private readonly Settings settings;
        private readonly MirrorWindow window = new MirrorWindow();
        private readonly ManualResetEvent stopSignal = new ManualResetEvent(false);
        private readonly AutoResetEvent presented = new AutoResetEvent(false);
        private readonly int[] histogramCount = new int[32768];
        private readonly byte[] premultiply = new byte[65536];
        private IntPtr windowHandle;
        private Thread worker;
        private volatile bool stopped;
        private volatile int validFrames;
        private bool ready;
        private volatile bool hidden;

        public readonly IntPtr Target;
        public event Action Ready;
        public event Action<string> Failed;

        public MirrorEngine(IntPtr target, Settings settings)
        {
            Target = target;
            this.settings = settings;
            for (int a = 0; a < 256; a++)
                for (int c = 0; c < 256; c++)
                    premultiply[(a << 8) | c] = (byte)((a * c + 127) / 255);
        }

        public IntPtr Handle { get { return windowHandle; } }
        public int ValidFrames { get { return validFrames; } }

        public void Start()
        {
            window.Show();
            windowHandle = window.Handle;
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Start();
        }

        public void Dispose()
        {
            if (stopped) return;
            stopped = true;
            stopSignal.Set();
            if (worker != null) worker.Join(1000);
            window.Close();
            window.Dispose();
        }

        // Roda fora da thread da interface: a captura nunca trava o painel nem o mouse.
        private void Loop()
        {
            Surface surface = null;
            int[] pixels = null;
            long lastSignature = 0;
            int failures = 0;
            try
            {
                while (!stopped && Native.IsWindow(Target))
                {
                    Native.RECT outer;
                    if (Native.IsIconic(Target) || !Native.IsWindowVisible(Target) || Native.IsCloaked(Target)
                        || Native.IsHungAppWindow(Target) || !Native.GetWindowRect(Target, out outer)
                        || outer.Right <= outer.Left || outer.Bottom <= outer.Top)
                    {
                        Post(Hide);
                        lastSignature = 0;
                        stopSignal.WaitOne(200);
                        continue;
                    }
                    int width = outer.Right - outer.Left;
                    int height = outer.Bottom - outer.Top;
                    if (surface == null || surface.Width != width || surface.Height != height)
                    {
                        if (surface != null) surface.Dispose();
                        surface = null;
                        surface = new Surface(width, height);
                        pixels = new int[width * height];
                        lastSignature = 0;
                    }

                    bool captured = Native.PrintWindow(Target, surface.Dc, Native.PW_RENDERFULLCONTENT);
                    Native.GdiFlush();
                    Marshal.Copy(surface.Bits, pixels, 0, pixels.Length);

                    // Ignora as bordas invisiveis que o Windows coloca ao redor das janelas.
                    int left = 0, top = 0, right = width, bottom = height;
                    Native.RECT frame;
                    if (Native.FrameBounds(Target, out frame))
                    {
                        left = Math.Max(0, frame.Left - outer.Left);
                        top = Math.Max(0, frame.Top - outer.Top);
                        right = Math.Min(width, frame.Right - outer.Left);
                        bottom = Math.Min(height, frame.Bottom - outer.Top);
                    }

                    List<int> backgrounds = captured ? FindBackgrounds(pixels, width, left, top, right, bottom) : null;
                    if (backgrounds == null)
                    {
                        if (++failures >= FailureLimit)
                        {
                            Fail("o Windows não conseguiu capturar a imagem do VS Code");
                            break;
                        }
                        stopSignal.WaitOne(100);
                        continue;
                    }
                    failures = 0;
                    validFrames++;

                    int textAlpha = settings.TextOpacity * 255 / 100;
                    int backAlpha = settings.BackOpacity * 255 / 100;
                    long signature = Signature(pixels, outer, textAlpha, backAlpha);
                    if (signature == lastSignature && !hidden)
                    {
                        stopSignal.WaitOne(60);
                        continue;
                    }
                    lastSignature = signature;

                    Compose(pixels, width, left, top, right, bottom, backgrounds, textAlpha, backAlpha);
                    Marshal.Copy(pixels, 0, surface.Bits, pixels.Length);

                    Surface current = surface;
                    Native.RECT position = outer;
                    presented.Reset();
                    Post(delegate { Present(current, position); });
                    // Espera a exibicao terminar antes de reutilizar o bitmap.
                    while (WaitHandle.WaitAny(new WaitHandle[] { presented, stopSignal }, 500) == WaitHandle.WaitTimeout) { }
                    stopSignal.WaitOne(15);
                }
            }
            catch (Exception e)
            {
                Fail(e.Message);
            }
            finally
            {
                if (surface != null) surface.Dispose();
            }
        }

        private void Post(MethodInvoker action)
        {
            if (stopped) return;
            try
            {
                window.BeginInvoke((MethodInvoker)delegate { if (!stopped) action(); });
            }
            catch (InvalidOperationException) { } // janela ja fechada
        }

        private void Fail(string reason)
        {
            Post(delegate { if (Failed != null) Failed(reason); });
        }

        private void Hide()
        {
            if (hidden) return;
            hidden = true;
            Native.ShowWindowAsync(windowHandle, Native.SW_HIDE);
        }

        private void Present(Surface surface, Native.RECT position)
        {
            try
            {
                Native.POINT destination = new Native.POINT();
                destination.X = position.Left;
                destination.Y = position.Top;
                Native.SIZE size = new Native.SIZE();
                size.Width = surface.Width;
                size.Height = surface.Height;
                Native.POINT source = new Native.POINT();
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = 1; // alfa por pixel
                if (!Native.UpdateLayeredWindow(windowHandle, IntPtr.Zero, ref destination, ref size,
                        surface.Dc, ref source, 0, ref blend, Native.ULW_ALPHA))
                {
                    if (Failed != null) Failed("o Windows recusou a imagem (erro " + Marshal.GetLastWin32Error() + ")");
                    return;
                }
                bool wasHidden = hidden;
                hidden = false;
                if (wasHidden) Native.ShowWindowAsync(windowHandle, Native.SW_SHOWNOACTIVATE);
                if (!ready || wasHidden) Native.SetTopmost(windowHandle, true);
                if (!ready)
                {
                    ready = true;
                    if (Ready != null) Ready();
                }
            }
            finally { presented.Set(); }
        }

        // Ate 3 cores mais frequentes. Retorna null se a imagem for de uma cor so
        // (captura vazia), para o VS Code nunca ficar invisivel sem uma copia valida.
        private List<int> FindBackgrounds(int[] pixels, int width, int left, int top, int right, int bottom)
        {
            Array.Clear(histogramCount, 0, histogramCount.Length);
            int[] sample = new int[32768];
            int total = 0;
            for (int y = top; y < bottom; y += 3)
                for (int x = left + (y % 7); x < right; x += 7)
                {
                    int p = pixels[y * width + x];
                    int bin = ((p >> 9) & 0x7C00) | ((p >> 6) & 0x03E0) | ((p >> 3) & 0x001F);
                    histogramCount[bin]++;
                    sample[bin] = p;
                    total++;
                }
            if (total == 0) return null;

            List<int> result = new List<int>();
            for (int n = 0; n < 3; n++)
            {
                int best = 0;
                for (int i = 1; i < histogramCount.Length; i++)
                    if (histogramCount[i] > histogramCount[best]) best = i;
                int count = histogramCount[best];
                if (n == 0 && count > total - Math.Max(2, total / 1000)) return null;
                if (n > 0 && count < total * 6 / 100) break;
                result.Add(sample[best]);
                histogramCount[best] = 0;
            }
            return result;
        }

        private static long Signature(int[] pixels, Native.RECT r, int textAlpha, int backAlpha)
        {
            unchecked
            {
                long hash = 1469598103934665603L;
                for (int i = 0; i < pixels.Length; i++) hash = (hash ^ pixels[i]) * 1099511628211L;
                foreach (int v in new int[] { r.Left, r.Top, r.Right, r.Bottom, textAlpha, backAlpha })
                    hash = (hash ^ v) * 1099511628211L;
                return hash;
            }
        }

        private void Compose(int[] pixels, int width, int left, int top, int right, int bottom,
            List<int> backgrounds, int textAlpha, int backAlpha)
        {
            // Transicao suave entre fundo e letra preserva o contorno das fontes.
            int[] alphaByDistance = new int[256];
            for (int d = 0; d < 256; d++)
            {
                double t = (d - BackgroundDistance) / (double)(FullTextDistance - BackgroundDistance);
                t = Math.Max(0.0, Math.Min(1.0, t));
                alphaByDistance[d] = (int)Math.Round(backAlpha + (textAlpha - backAlpha) * t);
            }
            int[] colors = backgrounds.ToArray();
            int height = pixels.Length / width;
            int lastInput = 0, lastOutput = 0;
            bool cached = false;

            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                if (y < top || y >= bottom) { Array.Clear(pixels, row, width); continue; }
                for (int x = 0; x < width; x++)
                {
                    int index = row + x;
                    if (x < left || x >= right) { pixels[index] = 0; continue; }
                    int p = pixels[index] & 0x00FFFFFF;
                    if (!cached || p != lastInput)
                    {
                        int r = (p >> 16) & 255, g = (p >> 8) & 255, b = p & 255;
                        int distance = 255;
                        for (int i = 0; i < colors.Length; i++)
                        {
                            int c = colors[i];
                            int dr = Math.Abs(r - ((c >> 16) & 255));
                            int dg = Math.Abs(g - ((c >> 8) & 255));
                            int db = Math.Abs(b - (c & 255));
                            int d = Math.Max(dr, Math.Max(dg, db));
                            if (d < distance) distance = d;
                        }
                        int a = alphaByDistance[distance];
                        lastInput = p;
                        lastOutput = (a << 24) | (premultiply[(a << 8) | r] << 16)
                            | (premultiply[(a << 8) | g] << 8) | premultiply[(a << 8) | b];
                        cached = true;
                    }
                    pixels[index] = lastOutput;
                }
            }
        }
    }
}
