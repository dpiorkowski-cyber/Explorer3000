using QRCoder;

namespace Explorer3000.Services.Sharing;

/// <summary>Kod QR adresu strony HTTPS (QRCoder, PNG bez System.Drawing - ten sam kod na Windows i Linuksie).</summary>
public static class ShareQr
{
    /// <summary>Obraz PNG kodu (czarne moduły na białym, z marginesem).</summary>
    public static byte[] Png(string text, int pixelsPerModule = 8)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }
}
