using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;

namespace GuiPilot;

// The Win32 capture interop is required to target a HWND without opening the system picker.
internal static class Wgc
{
    private static readonly Guid CaptureInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid CaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid BorderControl = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");
    private static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int NewItem(IntPtr factory, IntPtr hwnd, in Guid identifier, out IntPtr item);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutBoolean(IntPtr self, byte value);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint size, out IntPtr result);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, in Guid iid, out IntPtr result);

    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, uint driver, IntPtr software,
        uint flags, IntPtr levels, uint levelCount, uint sdk, out IntPtr device, out uint level, out IntPtr context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Native.Rect rect, int size);

    internal static Bitmap? TryFrame(WindowInfo window, CancellationToken token)
    {
        try
        {
            if (!GraphicsCaptureSession.IsSupported()) return null;
            var item = CreateItem(window.Handle);
            using var device = CreateDevice();
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            if (!DisableBorder(session)) return null;
            session.StartCapture();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 700)
            {
                token.ThrowIfCancellationRequested();
                using var frame = pool.TryGetNextFrame();
                if (frame is not null)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromMilliseconds(800));
                    using var software = Copy(frame.Surface).WaitAsync(deadline.Token).GetAwaiter().GetResult();
                    var full = window.Rect;
                    var visible = DwmGetWindowAttribute(window.Handle, 9, out var bounds, Marshal.SizeOf<Native.Rect>()) == 0
                        ? bounds.ToRectangle() : full;
                    using var pixels = ToBitmap(software);
                    var result = new Bitmap(full.Width, full.Height, PixelFormat.Format32bppArgb);
                    using var graphics = Graphics.FromImage(result);
                    var width = Math.Min(frame.ContentSize.Width, pixels.Width);
                    var height = Math.Min(frame.ContentSize.Height, pixels.Height);
                    graphics.DrawImage(pixels, new Rectangle(visible.X - full.X, visible.Y - full.Y, width, height),
                        new Rectangle(0, 0, width, height), GraphicsUnit.Pixel);
                    return result;
                }
                token.WaitHandle.WaitOne(16);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException or ArgumentException or
            InvalidOperationException or TypeLoadException or EntryPointNotFoundException or UnauthorizedAccessException) { }
        return null;
    }

    private static async Task<SoftwareBitmap> Copy(IDirect3DSurface surface) =>
        await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Ignore);

    private static Bitmap ToBitmap(SoftwareBitmap source)
    {
        var stride = checked(source.PixelWidth * 4);
        var bytes = new byte[checked(stride * source.PixelHeight)];
        var buffer = new global::Windows.Storage.Streams.Buffer((uint)bytes.Length) { Length = (uint)bytes.Length };
        source.CopyToBuffer(buffer);
        using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
        var bitmap = new Bitmap(source.PixelWidth, source.PixelHeight, PixelFormat.Format32bppRgb);
        var locked = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (var row = 0; row < bitmap.Height; row++)
                Marshal.Copy(bytes, row * stride, IntPtr.Add(locked.Scan0, row * locked.Stride), stride);
        }
        finally { bitmap.UnlockBits(locked); }
        return bitmap;
    }

    private static GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, (uint)name.Length, out var text));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, CaptureInterop, out var factory));
            try
            {
                Marshal.ThrowExceptionForHR(Method<NewItem>(factory, 3)(factory, hwnd, CaptureItem, out var capture));
                try { return MarshalInspectable<GraphicsCaptureItem>.FromAbi(capture); }
                finally { Marshal.Release(capture); }
            }
            finally { Marshal.Release(factory); }
        }
        finally { WindowsDeleteString(text); }
    }

    private static IDirect3DDevice CreateDevice()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7,
            out var device, out _, out var context));
        try
        {
            var iid = DxgiDevice;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref iid, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var direct));
                try { return MarshalInterface<IDirect3DDevice>.FromAbi(direct); }
                finally { Marshal.Release(direct); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally
        {
            Marshal.Release(context);
            Marshal.Release(device);
        }
    }

    private static bool DisableBorder(GraphicsCaptureSession session)
    {
        var abi = Abi(session);
        var iid = BorderControl;
        if (Marshal.QueryInterface(abi, ref iid, out var border) < 0) return false;
        try { return Method<PutBoolean>(border, 7)(border, 0) >= 0; }
        finally { Marshal.Release(border); }
    }

    private static IntPtr Abi(object projected) => ((IWinRTObject)projected).NativeObject.ThisPtr;

    private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
}
