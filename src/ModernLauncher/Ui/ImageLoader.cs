using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ModernLauncher.Ui;

/// <summary>Decodes a picture for the built-in viewer, off the UI thread, turned the way the camera recorded it.</summary>
internal static class ImageLoader
{
    /// <summary>Formats Windows can show without extra apps; WebP/HEIC work when their Windows extensions are installed.</summary>
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif", ".jxr", ".wdp"
    };

    public static bool IsImage(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>Null when the file cannot be read or Windows has no decoder for it.</summary>
    public static Task<ImageSource?> LoadAsync(string path, int maximumWidth) => Task.Run(() => Load(path, maximumWidth));

    internal static ImageSource? Load(string path, int maximumWidth)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var rotation = RotationOf(frame.Metadata as BitmapMetadata);
            var sideways = rotation is 90 or 270;
            var width = sideways ? frame.PixelHeight : frame.PixelWidth;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad; // Read fully now, so the file is not kept open.
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            // Large photos are decoded at screen size: faster and far less memory.
            if (width > maximumWidth)
            {
                if (sideways) image.DecodePixelHeight = maximumWidth;
                else image.DecodePixelWidth = maximumWidth;
            }
            image.EndInit();
            image.Freeze();
            if (rotation == 0) return image;
            var turned = new TransformedBitmap(image, new RotateTransform(rotation));
            turned.Freeze();
            return turned;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException
                                       or FileFormatException)
        {
            return null;
        }
    }

    /// <summary>EXIF orientation 6 / 3 / 8 → 90 / 180 / 270 degrees; mirrored variants are shown unmirrored.</summary>
    private static int RotationOf(BitmapMetadata? metadata)
    {
        object? value = null;
        try { value = metadata?.GetQuery("System.Photo.Orientation"); }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException) { }
        return value is ushort orientation ? orientation switch { 3 or 4 => 180, 5 or 6 => 90, 7 or 8 => 270, _ => 0 } : 0;
    }
}
