namespace PlxBookCompanion.Services;

/// <summary>
/// Cover scaling. System.Drawing on Windows, CoreGraphics
/// and ImageIO on macOS, chosen at compile time.
/// </summary>
public class ImageResizeService
{
    public Task<byte[]> ResizeAsync(byte[] imageData, int maxSize = 450)
    {
        if (imageData.Length == 0) return Task.FromResult(imageData);

#if WINDOWS
        using var ms = new MemoryStream(imageData);
        using var original = new System.Drawing.Bitmap(ms);

        if (original.Width <= maxSize && original.Height <= maxSize) return Task.FromResult(imageData);

        var ratio = Math.Min((float)maxSize / original.Width, (float)maxSize / original.Height);
        var newWidth = Math.Max(1, (int)(original.Width * ratio));
        var newHeight = Math.Max(1, (int)(original.Height * ratio));

        using var resized = new System.Drawing.Bitmap(newWidth, newHeight);
        using (var g = System.Drawing.Graphics.FromImage(resized))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(original, 0, 0, newWidth, newHeight);
        }

        using var output = new MemoryStream();
        resized.Save(output, System.Drawing.Imaging.ImageFormat.Jpeg);
        return Task.FromResult(output.ToArray());
#else
        // macOS/Catalyst: Use ImageIO for resizing (more compatible across versions)
        using var data = Foundation.NSData.FromArray(imageData);
        using var imageSource = ImageIO.CGImageSource.FromData(data);
        if (imageSource == null) return Task.FromResult(imageData);

        using var cgImage = imageSource.CreateImage(0, null!);
        if (cgImage == null) return Task.FromResult(imageData);

        var width = (float)cgImage.Width;
        var height = (float)cgImage.Height;

        if (width <= maxSize && height <= maxSize) return Task.FromResult(imageData);
        if (width <= 0 || height <= 0) return Task.FromResult(imageData);

        var ratio = Math.Min(maxSize / width, maxSize / height);
        var newWidth = Math.Max(1, (int)(width * ratio));
        var newHeight = Math.Max(1, (int)(height * ratio));

        // Create resized image using CoreGraphics
        using var colorSpace = CoreGraphics.CGColorSpace.CreateSrgb();
        if (colorSpace == null) return Task.FromResult(imageData);

        using var context = new CoreGraphics.CGBitmapContext(
            null, newWidth, newHeight, 8, newWidth * 4,
            colorSpace, CoreGraphics.CGBitmapFlags.PremultipliedLast);

        if (context == null || context.Handle == IntPtr.Zero) return Task.FromResult(imageData);

        context.InterpolationQuality = CoreGraphics.CGInterpolationQuality.High;
        context.DrawImage(new CoreGraphics.CGRect(0, 0, newWidth, newHeight), cgImage);

        using var resizedImage = context.ToImage();
        if (resizedImage == null) return Task.FromResult(imageData);

        // Convert to JPEG using ImageIO
        using var outputData = new Foundation.NSMutableData();
        using var destination = ImageIO.CGImageDestination.Create(outputData, "public.jpeg", 1);
        if (destination == null) return Task.FromResult(imageData);

        var options = new ImageIO.CGImageDestinationOptions { LossyCompressionQuality = 0.85f };
        destination.AddImage(resizedImage, options);
        destination.Close();

        return Task.FromResult(outputData.ToArray());
#endif
    }
}
