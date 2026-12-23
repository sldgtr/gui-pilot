using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace GuiPilot;

internal sealed class Capture
{
    private readonly Settings settings;
    internal Capture(Settings settings) => this.settings = settings;

    internal sealed record Word(string Text, Rectangle Rect);
    internal sealed record Line(string Text, Rectangle Rect, Word[] Words);

    internal static bool Contains(string line, string query)
    {
        if (line.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (!query.Any(character => character is >= '\u3400' and <= '\u9fff')) return false;
        return string.Concat(line.Where(character => !char.IsWhiteSpace(character)))
            .Contains(string.Concat(query.Where(character => !char.IsWhiteSpace(character))), StringComparison.OrdinalIgnoreCase);
    }
    internal sealed record Shot(string Path, int Width, int Height, double DpiScale, string Method, bool RestoredFromMinimized,
        int MarkCount, string? ImageBase64, Rectangle Region, string? RawPath);

    internal static string[] Languages() => OcrEngine.AvailableRecognizerLanguages.Select(lang => lang.LanguageTag).ToArray();

    internal static Line[] Recognize(Bitmap image, Point offset, string? language, CancellationToken token)
    {
        // The Windows engine limits the longest dimension of its input.
        var limit = (int)OcrEngine.MaxImageDimension;
        using var pixels = Scaled(image, limit);
        var ratio = image.Width / (double)pixels.Width;
        var bytes = new byte[pixels.Width * pixels.Height * 4];
        var lockData = pixels.LockBits(new Rectangle(0, 0, pixels.Width, pixels.Height), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            for (var line = 0; line < pixels.Height; line++)
                Marshal.Copy(IntPtr.Add(lockData.Scan0, line * lockData.Stride), bytes, line * pixels.Width * 4, pixels.Width * 4);
        }
        finally { pixels.UnlockBits(lockData); }

        using var writer = new DataWriter();
        writer.WriteBytes(bytes);
        using var software = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
            pixels.Width, pixels.Height, BitmapAlphaMode.Ignore);
        var preferred = new Language(language ?? "zh-Hans-CN");
        var engine = OcrEngine.TryCreateFromLanguage(preferred) ?? OcrEngine.TryCreateFromUserProfileLanguages() ??
            OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(item => item is not null);
        if (engine is null) throw new PilotException("ocr_language_unavailable", "No Windows OCR language available.");
        var result = RecognizeAsync(engine, software).WaitAsync(token).GetAwaiter().GetResult();

        Rectangle Rect(global::Windows.Foundation.Rect box) => new((int)Math.Round(box.X * ratio) + offset.X,
            (int)Math.Round(box.Y * ratio) + offset.Y, (int)Math.Round(box.Width * ratio), (int)Math.Round(box.Height * ratio));
        return result.Lines.Select(line =>
        {
            var words = line.Words.Select(word => new Word(word.Text, Rect(word.BoundingRect))).ToArray();
            return new Line(line.Text, words.Select(word => word.Rect).Aggregate(Rectangle.Empty,
                (bounds, word) => bounds.IsEmpty ? word : Rectangle.Union(bounds, word)), words);
        }).ToArray();
    }

    private static async Task<OcrResult> RecognizeAsync(OcrEngine engine, SoftwareBitmap bitmap) =>
        await engine.RecognizeAsync(bitmap);

    internal static (Bitmap Bitmap, Rectangle Region, string Method, double Dpi) Frame(WindowInfo? window, JsonNode args, bool allowWgc, CancellationToken token)
    {
        var all = SystemInformation.VirtualScreen;
        var screen = args.Has("monitor") ? Screen.AllScreens.ElementAtOrDefault(args.Num("monitor")) ??
            throw new PilotException("monitor_not_found") : null;
        var bounds = window?.Rect ?? screen?.Bounds ?? all;
        if (bounds.Width <= 0 || bounds.Height <= 0 || (long)bounds.Width * bounds.Height > 100_000_000)
            throw new PilotException("invalid_capture_bounds");

        var wgc = window is not null && allowWgc ? Wgc.TryFrame(window, token) : null;
        var bitmap = wgc ?? new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        try
        {
            if (wgc is null)
            using (var graphics = Graphics.FromImage(bitmap))
            {
                if (window is not null)
                {
                    var dc = graphics.GetHdc();
                    try
                    {
                        if (!Native.PrintWindow(window.Handle, dc, 2) && !Native.PrintWindow(window.Handle, dc, 0))
                            throw new PilotException("capture_failed", "No background image available.");
                    }
                    finally { graphics.ReleaseHdc(dc); }
                }
                else graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            }
            var method = wgc is not null ? "windows_graphics_capture" : window is null ? "bitblt" : "print_window";
            var dpi = window?.DpiScale ?? (screen is not null &&
                Native.GetDpiForMonitor(Native.MonitorFromPoint(screen.Bounds.Location, 2), 0, out var x, out _) == 0
                    ? x / 96d : Native.GetDpiForSystem() / 96d);
            if (args["region"] is not JsonObject region) return (bitmap, new Rectangle(Point.Empty, bounds.Size), method, dpi);
            var screenPoint = Coordinates.Screen(region.Num("x"), region.Num("y"), region.Str("space"), bounds);
            var crop = Rectangle.Intersect(new Rectangle(Point.Empty, bounds.Size),
                new Rectangle(screenPoint.X - bounds.X, screenPoint.Y - bounds.Y, region.Num("width"), region.Num("height")));
            if (crop.Width <= 0 || crop.Height <= 0) throw new PilotException("empty_capture_region");
            var cropped = bitmap.Clone(crop, PixelFormat.Format32bppArgb);
            bitmap.Dispose();
            return (cropped, crop, method, dpi);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal Shot Save(Bitmap raw, Rectangle region, string method, double dpi, bool restored, bool includeImage,
        IReadOnlyList<ElementInfo>? marks)
    {
        Directory.CreateDirectory(settings.Shots);
        var stem = Path.Combine(settings.Shots, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..8]);
        var rawPath = stem + ".png";
        raw.Save(rawPath, ImageFormat.Png);
        if (marks is null)
            return new Shot(rawPath, raw.Width, raw.Height, dpi, method, restored, 0, Encode(raw, includeImage), region, null);
        using var labeled = Annotate(raw, region, marks);
        var somPath = stem + "_som.png";
        labeled.Save(somPath, ImageFormat.Png);
        return new Shot(somPath, labeled.Width, labeled.Height, dpi, method, restored, marks.Count,
            Encode(labeled, includeImage), region, rawPath);
    }

    private static Bitmap Annotate(Bitmap image, Rectangle region, IReadOnlyList<ElementInfo> marks)
    {
        const int stepY = 21, stepX = 44;
        var columns = Math.Max(1, image.Width / stepX);
        var footerRows = (marks.Count + columns - 1) / columns;
        var canvas = new Bitmap(image.Width, image.Height + footerRows * stepY, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(canvas);
        graphics.Clear(Color.FromArgb(28, 28, 28));
        graphics.DrawImageUnscaled(image, 0, 0);
        using var border = new Pen(Color.FromArgb(220, 20, 35), 2);
        using var background = new SolidBrush(Color.FromArgb(165, 0, 20));
        using var font = new Font("Segoe UI", 11, FontStyle.Bold, GraphicsUnit.Pixel);
        var taken = new List<Rectangle>();
        var footer = 0;

        foreach (var mark in marks)
        {
            var rect = Coordinates.Relative(mark.Rect, region.Location);
            if (rect.Width > 0 && rect.Height > 0) graphics.DrawRectangle(border, rect);
        }
        foreach (var mark in marks)
        {
            var rect = Coordinates.Relative(mark.Rect, region.Location);
            var candidate = new Rectangle(Math.Clamp(rect.X, 0, Math.Max(0, image.Width - stepX)),
                Math.Clamp(rect.Y, 0, Math.Max(0, image.Height - stepY)), stepX - 3, stepY - 2);
            if (image.Width < stepX || image.Height < stepY || !rect.IntersectsWith(new Rectangle(Point.Empty, image.Size)) ||
                taken.Any(label => label.IntersectsWith(candidate)))
            {
                candidate.Location = new Point(footer % columns * stepX, image.Height + footer / columns * stepY);
                footer++;
                if (rect.IntersectsWith(new Rectangle(Point.Empty, image.Size)))
                    graphics.DrawLine(border, candidate.Left + 6, candidate.Top, rect.Left, rect.Top);
            }
            taken.Add(candidate);
            graphics.FillRectangle(background, candidate);
            graphics.DrawString(mark.Ref, font, Brushes.White, new PointF(candidate.Left + 3, candidate.Top + 2));
        }
        return canvas;
    }

    private static string? Encode(Bitmap image, bool include)
    {
        if (!include) return null;
        using var scaled = Scaled(image, 1280);
        using var stream = new MemoryStream();
        scaled.Save(stream, ImageFormat.Png);
        return Convert.ToBase64String(stream.ToArray());
    }

    private static Bitmap Scaled(Bitmap image, int longest)
    {
        var scale = Math.Min(1d, longest / (double)Math.Max(image.Width, image.Height));
        var bitmap = new Bitmap(Math.Max(1, (int)Math.Round(image.Width * scale)),
            Math.Max(1, (int)Math.Round(image.Height * scale)), PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(image, new Rectangle(Point.Empty, bitmap.Size));
        return bitmap;
    }

    internal void Cleanup()
    {
        if (!Directory.Exists(settings.Shots)) return;
        long bytes = 0;
        foreach (var item in new DirectoryInfo(settings.Shots).EnumerateFiles("*.png").OrderByDescending(file => file.LastWriteTimeUtc))
        {
            bytes += item.Length;
            if (item.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-3) || bytes > 500L * 1024 * 1024)
            {
                try { item.Delete(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
