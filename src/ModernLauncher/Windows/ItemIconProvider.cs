using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ModernLauncher.Windows;

/// <summary>Windows Shell icons, including directories and shortcut targets. Never runs on the UI thread.</summary>
internal static class ItemIconProvider
{
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<(string Target, bool Large, TaskCompletionSource<ImageSource?> Completion)> Requests = new();

    static ItemIconProvider()
    {
        for (var i = 0; i < 2; i++)
        {
            var thread = new Thread(Work) { IsBackground = true, Name = "Launcher shell icons" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    /// <param name="large">For enlarged tiles: 256px icons (when the icon has one) and larger thumbnails.</param>
    public static async Task<ImageSource?> GetAsync(string target, bool large = false)
    {
        var key = (large ? "L|" : "") + target;
        var task = Cache.GetOrAdd(key, _ =>
        {
            var completion = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Requests.Add((target, large, completion));
            return completion.Task;
        });
        var image = await task.ConfigureAwait(false);
        if (image is null) Cache.TryRemove(key, out _); // Broken/offline links can recover on the next render.
        return image;
    }

    private static void Work()
    {
        var initialized = CoInitializeEx(IntPtr.Zero, 2) >= 0;
        try
        {
            foreach (var request in Requests.GetConsumingEnumerable())
            {
                try { request.Completion.TrySetResult(Read(request.Target, request.Large)); }
                catch (Exception) { request.Completion.TrySetResult(null); }
            }
        }
        finally { if (initialized) CoUninitialize(); }
    }

    private static ImageSource? Read(string target, bool largeTile)
    {
        var path = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
        if (path.Length == 0) return null;
        var attributes = 0u;
        var flags = 0x4100u; // SHGFI_ICON | SHGFI_SYSICONINDEX | SHGFI_LARGEICON (0)
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https")
            {
                path = "website.url"; attributes = 0x80; flags |= 0x10; // Associated browser; no network requests.
            }
            else if (uri.IsFile) path = uri.LocalPath;
        }
        if ((flags & 0x10) == 0 && File.Exists(path) && ReadThumbnail(path, largeTile ? 256 : 192) is { } thumbnail) return thumbnail;
        if ((flags & 0x10) == 0 && !File.Exists(path) && !Directory.Exists(path))
        {
            attributes = 0x80;
            flags |= 0x10; // File-type fallback for unavailable files.
        }
        var result = SHGetFileInfo(path, attributes, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), flags);
        if (result == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;
        var icon = info.Icon;
        try
        {
            // SHIL_JUMBO (256px) for enlarged tiles, unless the icon only has small images (then Windows
            // draws it 48px in the corner of a 256px square, which would look tiny).
            if (largeTile && FromImageList(4, info.IconIndex) is { } jumbo && !OnlyTopLeftDrawn(jumbo)) return jumbo;
            if (FromImageList(2, info.IconIndex) is { } extraLarge) return extraLarge;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(icon); }
    }

    private static BitmapSource? FromImageList(int size, int index)
    {
        var imageListId = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
        if (SHGetImageList(size, ref imageListId, out var list) < 0 || list == IntPtr.Zero) return null;
        try
        {
            var handle = ImageList_GetIcon(list, index, 1);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DestroyIcon(handle); }
        }
        finally { Marshal.Release(list); }
    }

    private static bool OnlyTopLeftDrawn(BitmapSource image)
    {
        if (image.PixelWidth <= 64) return true;
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        for (var y = 0; y < converted.PixelHeight; y++)
        for (var x = 0; x < converted.PixelWidth; x++)
            if ((x >= 64 || y >= 64) && pixels[y * stride + x * 4 + 3] > 16) return false;
        return true;
    }

    /// <summary>Explorer-style thumbnail (images, videos, PDFs…). Null for files that only have an icon (exe, lnk…).</summary>
    private static ImageSource? ReadThumbnail(string path, int size)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".lnk" or ".url" or ".exe" or ".ico") return null;
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) < 0 || factory is null) return null;
        try
        {
            // SIIGBF_THUMBNAILONLY: fail instead of returning the plain icon, so the icon path stays unchanged.
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, 0x8, out var bitmap) < 0 || bitmap == IntPtr.Zero)
                return null;
            try { return ToBitmapSource(bitmap); }
            finally { DeleteObject(bitmap); }
        }
        catch (Exception) { return null; }
        finally { Marshal.ReleaseComObject(factory); }
    }

    // CreateBitmapSourceFromHBitmap drops alpha (transparent PNGs turn black), so copy the 32bpp DIB directly.
    private static ImageSource? ToBitmapSource(IntPtr bitmap)
    {
        if (GetObject(bitmap, Marshal.SizeOf<NativeBitmap>(), out var info) == 0 || info.Bits == IntPtr.Zero ||
            info.BitsPixel != 32) return Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
        var width = info.Width;
        var height = Math.Abs(info.Height);
        var stride = info.WidthBytes;
        var pixels = new byte[stride * height];
        Marshal.Copy(info.Bits, pixels, 0, pixels.Length);
        if (info.Height > 0) // Bottom-up DIB.
        {
            var row = new byte[stride];
            for (var y = 0; y < height / 2; y++)
            {
                Buffer.BlockCopy(pixels, y * stride, row, 0, stride);
                Buffer.BlockCopy(pixels, (height - 1 - y) * stride, pixels, y * stride, stride);
                Buffer.BlockCopy(row, 0, pixels, (height - 1 - y) * stride, stride);
            }
        }
        var hasAlpha = false;
        for (var i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { hasAlpha = true; break; }
        if (!hasAlpha) for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255; // Opaque JPEG etc.
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        image.Freeze();
        return image;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width; public int Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    // https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-ishellitemimagefactory-getimage
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr handle, int size, out NativeBitmap bitmap);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    // https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shgetfileinfow
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    // SHIL_EXTRALARGE: acquire a 48px (or DPI-scaled) image, then downsample for display.
    // https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shgetimagelist
    [DllImport("shell32.dll")] private static extern int SHGetImageList(int size, ref Guid iid, out IntPtr list);
    [DllImport("comctl32.dll")] private static extern IntPtr ImageList_GetIcon(IntPtr list, int index, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}
