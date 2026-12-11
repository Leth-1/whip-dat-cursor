using System.Drawing.Imaging;

namespace WhipCursor;

/// <summary>
/// Click-through, always-on-top, per-pixel-alpha layered window. It only covers the
/// bounding box of the whip and is moved/resized with every UpdateLayeredWindow call,
/// so a frame costs only as many pixels as the whip actually occupies.
/// </summary>
internal sealed class OverlayWindow : NativeWindow, IDisposable
{
    const int WS_POPUP = unchecked((int)0x80000000);
    const int WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOPMOST = 0x00000008,
              WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOACTIVATE = 0x08000000;

    IntPtr memDC, dib, oldObj, bits;
    Bitmap bitmap;

    public int SurfaceSize { get; private set; }
    public Graphics Graphics { get; private set; }
    public event Action<int> HotKey;

    public OverlayWindow()
    {
        CreateHandle(new CreateParams
        {
            Caption = "WhipCursorOverlay",
            Style = WS_POPUP,
            ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            X = 0, Y = 0, Width = 1, Height = 1,
        });
    }

    /// <summary>Square premultiplied-ARGB DIB the renderer draws into (GDI+ writes straight into its memory).</summary>
    public void EnsureSurface(int size)
    {
        if (Graphics != null && size <= SurfaceSize) return;
        FreeSurface();
        var bih = new Native.BITMAPINFOHEADER
        {
            biSize = 40, biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        var screen = Native.GetDC(IntPtr.Zero);
        memDC = Native.CreateCompatibleDC(screen);
        Native.ReleaseDC(IntPtr.Zero, screen);
        dib = Native.CreateDIBSection(memDC, ref bih, 0, out bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection failed");
        oldObj = Native.SelectObject(memDC, dib);
        bitmap = new Bitmap(size, size, size * 4, PixelFormat.Format32bppPArgb, bits);
        Graphics = Graphics.FromImage(bitmap);
        SurfaceSize = size;
    }

    /// <summary>Pushes the sub-rectangle <paramref name="src"/> of the surface to the screen at origin+src.</summary>
    public void Present(Rectangle src, int originX, int originY)
    {
        if (src.Width <= 0 || src.Height <= 0) return;
        var dst = new Native.POINT(originX + src.X, originY + src.Y);
        var size = new Native.SIZE(src.Width, src.Height);
        var srcPt = new Native.POINT(src.X, src.Y);
        var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, memDC, ref srcPt, 0, ref blend, 2 /*ULW_ALPHA*/);
    }

    public void Show()
    {
        Native.ShowWindow(Handle, 4 /*SW_SHOWNOACTIVATE*/);
        BringToTop();
    }

    public void Hide() => Native.ShowWindow(Handle, 0 /*SW_HIDE*/);

    /// <summary>Re-asserts topmost so windows that became topmost later don't cover the whip.</summary>
    public void BringToTop() =>
        Native.SetWindowPos(Handle, new IntPtr(-1) /*HWND_TOPMOST*/, 0, 0, 0, 0,
            0x0001 | 0x0002 | 0x0010 | 0x0200 /*NOSIZE|NOMOVE|NOACTIVATE|NOOWNERZORDER*/);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY) HotKey?.Invoke(m.WParam.ToInt32());
        base.WndProc(ref m);
    }

    void FreeSurface()
    {
        Graphics?.Dispose(); Graphics = null;
        bitmap?.Dispose(); bitmap = null;
        if (memDC != IntPtr.Zero)
        {
            Native.SelectObject(memDC, oldObj);
            Native.DeleteObject(dib);
            Native.DeleteDC(memDC);
            memDC = dib = IntPtr.Zero;
        }
        SurfaceSize = 0;
    }

    public void Dispose()
    {
        FreeSurface();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
