using Windows.Graphics.Imaging;

namespace AndyScape.Services;

/// <summary>How bright a photo is on average, from 0 for black to 100 for white.</summary>
public static class Brightness
{
    /// <summary>Dark enough for the night. Of 200 photos from the sources that ship, hardly any below 30 looked like daytime.</summary>
    public static bool IsDark(int? brightness) => brightness < 30;

    /// <summary>Measures a picture. That decodes all of it, though at a small size, so it fails if Windows can't.</summary>
    public static async Task<int> MeasureAsync(BitmapDecoder decoder)
    {
        var small = new BitmapTransform { ScaledWidth = 320, ScaledHeight = Math.Max(1, 320 * decoder.PixelHeight / decoder.PixelWidth) };
        var decoded = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, small, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var pixels = decoded.DetachPixelData();
        long sum = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // Blue looks darkest to people and green brightest.
            sum += (114 * pixels[i]) + (587 * pixels[i + 1]) + (299 * pixels[i + 2]);
        }

        return (int)Math.Round(sum / (pixels.Length / 4.0) / 2550);
    }
}
