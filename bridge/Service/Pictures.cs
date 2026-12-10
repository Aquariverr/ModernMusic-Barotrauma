using SkiaSharp;

namespace ModernMusic.Bridge;

internal static class Pictures
{
    internal static byte[] Avatar(byte[] bytes) => Resize(bytes, 128, 4096, false);
    internal static byte[] Qr(byte[] bytes) => Resize(bytes, 256, 1024, true);

    private static byte[] Resize(byte[] bytes, int size, int limit, bool qr)
    {
        using var stream = new MemoryStream(bytes, false);
        using var codec = SKCodec.Create(stream) ?? throw Fault.Invalid();
        var info = codec.Info;
        int side = Math.Min(info.Width, info.Height);
        if (side < (qr ? 21 : 1) || info.Width > limit || info.Height > limit) throw Fault.Invalid();

        using var bitmap = new SKBitmap(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) throw Fault.Invalid();
        using var input = SKImage.FromBitmap(bitmap);
        using var surface = SKSurface.Create(new SKImageInfo(size, size)) ?? throw Fault.Invalid();
        var source = qr ? SKRect.Create(info.Width, info.Height) :
            SKRect.Create((info.Width - side) / 2, (info.Height - side) / 2, side, side);
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawImage(input, source, SKRect.Create(size, size),
            new SKSamplingOptions(qr ? SKFilterMode.Nearest : SKFilterMode.Linear));
        using var output = surface.Snapshot();
        using var png = output.Encode(SKEncodedImageFormat.Png, 100) ?? throw Fault.Invalid();
        return png.ToArray();
    }
}
