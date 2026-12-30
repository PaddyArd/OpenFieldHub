using System.Runtime.InteropServices;
using DeviceRepo.Core;

namespace DeviceRepo.Desktop.Services;

/// <param name="Box">In page units, counted from the top left.</param>
public sealed record PdfMatch(int Page, List<Avalonia.Rect> Box);

/// <summary>Draws and searches a PDF with PDFium, in a build without scripts. PDFium only takes one call at a time.</summary>
public sealed unsafe partial class PdfDocument : IDisposable
{
    private static readonly Lock One = new();
    private static readonly Lazy<bool> Loaded = new(() =>
    {
        if (!File.Exists(LibraryFile)) return false;
        NativeLibrary.SetDllImportResolver(typeof(PdfDocument).Assembly, (name, _, _) => name == Library ? NativeLibrary.Load(LibraryFile) : 0);
        try { lock (One) FPDF_InitLibrary(); return true; }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException) { return false; }
    });

    private const string Library = "pdfium";
    /// <summary>The installers can leave this file out, and then documents open in the system's own programs.</summary>
    private static string LibraryFile => Path.Combine(AppContext.BaseDirectory, "readers", OperatingSystem.IsWindows() ? "pdfium.dll" : "libpdfium.so");
    public static bool IsInstalled => Loaded.Value;

    private readonly GCHandle _data;
    private nint _document;
    public IReadOnlyList<Avalonia.Size> Pages { get; }

    public PdfDocument(byte[] data)
    {
        if (!IsInstalled) throw new DeviceRepoException("The built-in readers are not installed.");
        // PDFium reads from this memory for as long as the document is open.
        _data = GCHandle.Alloc(data, GCHandleType.Pinned);
        lock (One)
        {
            _document = FPDF_LoadMemDocument64(_data.AddrOfPinnedObject(), (nuint)data.Length, 0);
            if (_document == 0)
            {
                var error = FPDF_GetLastError().Value;
                _data.Free();
                throw new DeviceRepoException(error == 4 ? "This PDF is protected with a password. Open it with the system's program instead." : "This PDF is damaged and cannot be shown.");
            }
            var pages = new List<Avalonia.Size>();
            for (int i = 0, n = Math.Min(FPDF_GetPageCount(_document), 20_000); i < n; i++)
                pages.Add(FPDF_GetPageSizeByIndexF(_document, i, out var size) != 0 && size.Width > 0 && size.Height > 0 ? new(size.Width, size.Height) : new(595, 842));
            Pages = pages;
        }
    }

    public void Dispose()
    {
        lock (One)
        {
            if (_document == 0) return;
            FPDF_CloseDocument(_document);
            _document = 0;
            _data.Free();
        }
    }

    /// <summary>Draws a page into 32 bit pixels, blue first.</summary>
    public void Render(int page, nint pixels, int width, int height, int stride) => WithPage(page, p =>
    {
        var bitmap = FPDFBitmap_CreateEx(width, height, 4, pixels, stride);
        if (bitmap == 0) return;
        FPDFBitmap_FillRect(bitmap, 0, 0, width, height, new CULong(0xFFFFFFFF));
        FPDF_RenderPageBitmap(bitmap, p, 0, 0, width, height, 0, 1 /* with annotations */);
        FPDFBitmap_Destroy(bitmap);
    });

    public List<PdfMatch> Find(int page, string text)
    {
        var found = new List<PdfMatch>();
        WithPage(page, p =>
        {
            var letters = FPDFText_LoadPage(p);
            if (letters == 0) return;
            nint search;
            fixed (char* what = text) search = FPDFText_FindStart(letters, what, new CULong(0), 0);
            var size = Pages[page];
            while (search != 0 && found.Count < 200 && FPDFText_FindNext(search) != 0)
            {
                var boxes = new List<Avalonia.Rect>();
                for (int i = 0, n = FPDFText_CountRects(letters, FPDFText_GetSchResultIndex(search), FPDFText_GetSchCount(search)); i < n; i++)
                {
                    if (FPDFText_GetRect(letters, i, out var left, out var top, out var right, out var bottom) == 0) continue;
                    // In hundredths, because PDFium gives whole numbers. This also takes care of turned pages.
                    var (w, h) = ((int)(size.Width * 100), (int)(size.Height * 100));
                    if (FPDF_PageToDevice(p, 0, 0, w, h, 0, left, top, out var x1, out var y1) == 0 || FPDF_PageToDevice(p, 0, 0, w, h, 0, right, bottom, out var x2, out var y2) == 0) continue;
                    boxes.Add(new Avalonia.Rect(new Avalonia.Point(Math.Min(x1, x2) / 100.0, Math.Min(y1, y2) / 100.0), new Avalonia.Point(Math.Max(x1, x2) / 100.0, Math.Max(y1, y2) / 100.0)));
                }
                found.Add(new PdfMatch(page, boxes));
            }
            if (search != 0) FPDFText_FindClose(search);
            FPDFText_ClosePage(letters);
        });
        return found;
    }

    private void WithPage(int index, Action<nint> use)
    {
        lock (One)
        {
            if (_document == 0) return;
            var page = FPDF_LoadPage(_document, index);
            if (page == 0) return;
            try { use(page); } finally { FPDF_ClosePage(page); }
        }
    }

    // ---------------------------------------------------------------- PDFium

    [StructLayout(LayoutKind.Sequential)] private struct PageSize { public float Width, Height; }
    [LibraryImport(Library)] private static partial void FPDF_InitLibrary();
    [LibraryImport(Library)] private static partial nint FPDF_LoadMemDocument64(nint data, nuint size, nint password);
    [LibraryImport(Library)] private static partial CULong FPDF_GetLastError();
    [LibraryImport(Library)] private static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Library)] private static partial int FPDF_GetPageCount(nint document);
    [LibraryImport(Library)] private static partial int FPDF_GetPageSizeByIndexF(nint document, int index, out PageSize size);
    [LibraryImport(Library)] private static partial nint FPDF_LoadPage(nint document, int index);
    [LibraryImport(Library)] private static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Library)] private static partial nint FPDFBitmap_CreateEx(int width, int height, int format, nint pixels, int stride);
    [LibraryImport(Library)] private static partial void FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, CULong colour);
    [LibraryImport(Library)] private static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [LibraryImport(Library)] private static partial void FPDFBitmap_Destroy(nint bitmap);
    [LibraryImport(Library)] private static partial int FPDF_PageToDevice(nint page, int x, int y, int width, int height, int rotate, double pageX, double pageY, out int deviceX, out int deviceY);
    [LibraryImport(Library)] private static partial nint FPDFText_LoadPage(nint page);
    [LibraryImport(Library)] private static partial void FPDFText_ClosePage(nint text);
    [LibraryImport(Library)] private static partial nint FPDFText_FindStart(nint text, char* what, CULong flags, int start);
    [LibraryImport(Library)] private static partial int FPDFText_FindNext(nint search);
    [LibraryImport(Library)] private static partial int FPDFText_GetSchResultIndex(nint search);
    [LibraryImport(Library)] private static partial int FPDFText_GetSchCount(nint search);
    [LibraryImport(Library)] private static partial void FPDFText_FindClose(nint search);
    [LibraryImport(Library)] private static partial int FPDFText_CountRects(nint text, int start, int count);
    [LibraryImport(Library)] private static partial int FPDFText_GetRect(nint text, int index, out double left, out double top, out double right, out double bottom);
}
