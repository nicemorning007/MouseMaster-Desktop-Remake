using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MouseMaster.Windows.Interop;

// Read the requested rectangle once, in physical coordinates. No temporary files or capture loop.
internal static class ScreenPixels
{
    [DllImport("user32", SetLastError = true)]
    private static extern nint GetDC(nint window);
    [DllImport("user32")]
    private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32")]
    private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32")]
    private static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previous);
    [DllImport("gdi32", SetLastError = true)]
    private static extern bool StretchBlt(nint dest, int x, int y, int width, int height,
        nint source, int left, int top, int sourceWidth, int sourceHeight, uint operation);
    [DllImport("dwmapi")]
    private static extern int DwmFlush();

    internal static void Read(Rectangle area, int width, int height, int[] pixels, bool overlayHidden)
    {
        // Only wait for the compositor when a visible indicator or previous hint layer was hidden.
        if (overlayHidden) DwmFlush();
        using var image = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(image))
        {
            nint desktop = GetDC(0);
            if (desktop == 0) throw new Win32Exception();
            try
            {
                nint dc = graphics.GetHdc();
                try
                {
                    if (width != area.Width || height != area.Height)
                    {
                        SetStretchBltMode(dc, 4); // HALFTONE
                        SetBrushOrgEx(dc, 0, 0, 0);
                    }
                    if (!StretchBlt(dc, 0, 0, width, height, desktop, area.Left, area.Top,
                        area.Width, area.Height, 0x00CC0020)) // SRCCOPY
                        throw new Win32Exception();
                }
                finally { graphics.ReleaseHdc(dc); }
            }
            finally { ReleaseDC(0, desktop); }
        }
        var data = image.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            if (data.Stride == width * 4) Marshal.Copy(data.Scan0, pixels, 0, width * height);
            else
                for (int y = 0; y < height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width, width);
        }
        finally { image.UnlockBits(data); }
    }
}
