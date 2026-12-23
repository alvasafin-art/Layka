using System.Runtime.InteropServices;
using Avalonia;
using Layka.App.Dialogs;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App;

public sealed partial class MainWindow
{
    private async Task PrintDocument()
    {
        if (session is not { } editor || IsDragging || editor.ActiveArtboard?.IsPasteboard == true) return;
        try
        {
            using var image = DocumentRenderer.Flatten(editor.Document);
            using var opaque = new SKBitmap(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
            using (var canvas = new SKCanvas(opaque))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(image, 0, 0);
            }
            if (OperatingSystem.IsWindows())
                WindowsPrint.Show(this.TryGetPlatformHandle()?.Handle ?? 0, opaque, editor.Document.Resolution);
            else GtkPrint.Show(opaque, editor.Document.Resolution);
        }
        catch (Exception ex)
        {
            await Prompts.Alert(this, "Print…", Locale.T("Printing failed. You can also export to PDF.") + "\n" + ex.Message);
        }
    }

    // Preserve the document's physical size unless it exceeds the printable area.
    internal static (int Width, int Height) PrintSize(int width, int height, double ppi,
        double dpiX, double dpiY, double pageWidth, double pageHeight)
    {
        var w = width * dpiX / ppi;
        var h = height * dpiY / ppi;
        var scale = Math.Min(1, Math.Min(pageWidth / w, pageHeight / h));
        return (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
    }

    private static class WindowsPrint
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PrintDialog
        {
            public uint Size;
            public nint Owner, DevMode, DevNames, Dc;
            public uint Flags;
            public ushort From, To, Min, Max, Copies;
            public nint Instance, Data, PrintHook, SetupHook, PrintTemplate, SetupTemplate, PrintHandle, SetupHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DocInfo
        {
            public int Size;
            public string Title;
            public nint Output, DataType;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Dib
        {
            public int Size, Width, Height;
            public ushort Planes, Bits;
            public uint Compression, Length, X, Y, Used, Important;
        }

        [DllImport("comdlg32.dll")] static extern bool PrintDlgW(ref PrintDialog data);
        [DllImport("comdlg32.dll")] static extern uint CommDlgExtendedError();
        [DllImport("kernel32.dll")] static extern nint GlobalFree(nint memory);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
        [DllImport("gdi32.dll")] static extern int StartDocW(nint dc, ref DocInfo info);
        [DllImport("gdi32.dll")] static extern int StartPage(nint dc);
        [DllImport("gdi32.dll")] static extern int EndPage(nint dc);
        [DllImport("gdi32.dll")] static extern int EndDoc(nint dc);
        [DllImport("gdi32.dll")] static extern int AbortDoc(nint dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(nint dc, int cap);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(nint dc, int mode);
        [DllImport("gdi32.dll")] static extern int StretchDIBits(nint dc, int x, int y, int w, int h,
            int sx, int sy, int sw, int sh, nint data, ref Dib dib, uint usage, uint rop);

        public static void Show(nint owner, SKBitmap image, double ppi)
        {
            var dialog = new PrintDialog { Size = (uint)Marshal.SizeOf<PrintDialog>(), Owner = owner,
                Flags = 0x100 | 0x40000 | 0x80000 | 0xC, From = 1, To = 1, Min = 1, Max = 1, Copies = 1 };
            try
            {
                if (!PrintDlgW(ref dialog))
                {
                    if (CommDlgExtendedError() is > 0 and var error) throw new IOException($"PrintDlg {error:X}");
                    return;
                }
                var dc = dialog.Dc;
                int width = GetDeviceCaps(dc, 8), height = GetDeviceCaps(dc, 10);
                var (w, h) = PrintSize(image.Width, image.Height, ppi, GetDeviceCaps(dc, 88), GetDeviceCaps(dc, 90), width, height);
                var info = new DocInfo { Size = Marshal.SizeOf<DocInfo>(), Title = "Layka" };
                var dib = new Dib { Size = Marshal.SizeOf<Dib>(), Width = image.Width, Height = -image.Height, Planes = 1, Bits = 32 };
                if (StartDocW(dc, ref info) <= 0) throw new IOException("StartDoc");
                try
                {
                    if (StartPage(dc) <= 0) throw new IOException("StartPage");
                    SetStretchBltMode(dc, 4);
                    if (StretchDIBits(dc, (width - w) / 2, (height - h) / 2, w, h, 0, 0, image.Width, image.Height,
                        image.GetPixels(), ref dib, 0, 0xCC0020) is 0 or -1) throw new IOException("StretchDIBits");
                    if (EndPage(dc) <= 0 || EndDoc(dc) <= 0) throw new IOException("EndDoc");
                }
                catch { AbortDoc(dc); throw; }
            }
            finally
            {
                if (dialog.Dc != 0) DeleteDC(dialog.Dc);
                if (dialog.DevMode != 0) GlobalFree(dialog.DevMode);
                if (dialog.DevNames != 0) GlobalFree(dialog.DevNames);
            }
        }
    }

    private static class GtkPrint
    {
        const string Gtk = "libgtk-3.so.0", GObject = "libgobject-2.0.so.0", Cairo = "libcairo.so.2";
        private delegate void Draw(nint op, nint context, int page, nint data);
        [DllImport(Gtk)] static extern bool gtk_init_check(nint argc, nint argv);
        [DllImport(Gtk)] static extern nint gtk_print_operation_new();
        [DllImport(Gtk)] static extern void gtk_print_operation_set_n_pages(nint op, int count);
        [DllImport(Gtk)] static extern void gtk_print_operation_set_unit(nint op, int unit);
        [DllImport(Gtk)] static extern int gtk_print_operation_run(nint op, int action, nint parent, nint error);
        [DllImport(Gtk)] static extern double gtk_print_context_get_width(nint ctx);
        [DllImport(Gtk)] static extern double gtk_print_context_get_height(nint ctx);
        [DllImport(Gtk)] static extern nint gtk_print_context_get_cairo_context(nint ctx);
        [DllImport(GObject)] static extern ulong g_signal_connect_data(nint obj, string name, Draw cb, nint data, nint destroy, int flags);
        [DllImport(GObject)] static extern void g_object_unref(nint obj);
        [DllImport(Cairo)] static extern nint cairo_image_surface_create_for_data(nint data, int format, int w, int h, int stride);
        [DllImport(Cairo)] static extern void cairo_translate(nint ctx, double x, double y);
        [DllImport(Cairo)] static extern void cairo_scale(nint ctx, double x, double y);
        [DllImport(Cairo)] static extern void cairo_set_source_surface(nint ctx, nint surface, double x, double y);
        [DllImport(Cairo)] static extern void cairo_paint(nint ctx);
        [DllImport(Cairo)] static extern void cairo_surface_destroy(nint surface);

        public static void Show(SKBitmap image, double ppi)
        {
            if (!gtk_init_check(0, 0)) throw new IOException("GTK");
            var job = gtk_print_operation_new();
            Draw draw = (_, ctx, _, _) =>
            {
                var cr = gtk_print_context_get_cairo_context(ctx);
                var width = gtk_print_context_get_width(ctx);
                var height = gtk_print_context_get_height(ctx);
                var (w, h) = PrintSize(image.Width, image.Height, ppi, 72, 72, width, height);
                var surface = cairo_image_surface_create_for_data(image.GetPixels(), 1, image.Width, image.Height, image.RowBytes);
                cairo_translate(cr, (width - w) / 2, (height - h) / 2);
                cairo_scale(cr, (double)w / image.Width, (double)h / image.Height);
                cairo_set_source_surface(cr, surface, 0, 0);
                cairo_paint(cr);
                cairo_surface_destroy(surface);
            };
            try
            {
                gtk_print_operation_set_n_pages(job, 1);
                gtk_print_operation_set_unit(job, 1); // points
                g_signal_connect_data(job, "draw-page", draw, 0, 0, 0);
                if (gtk_print_operation_run(job, 0, 0, 0) == 0) throw new IOException("GTK print");
            }
            finally { g_object_unref(job); GC.KeepAlive(draw); }
        }
    }
}
