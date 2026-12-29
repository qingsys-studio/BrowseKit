using System.Text;

namespace BrowseKit.Setup;

internal static class PayloadFooter
{
    public const string Magic = "BKITSFX1";
    public const int MagicLength = 8;
    public const int LengthFieldSize = 8;
    public const int FooterSize = MagicLength + LengthFieldSize;

    public static bool TryRead(string exePath, out long zipOffset, out long zipLength)
    {
        zipOffset = 0;
        zipLength = 0;
        using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < FooterSize) return false;
        stream.Seek(-FooterSize, SeekOrigin.End);
        Span<byte> footer = stackalloc byte[FooterSize];
        if (stream.Read(footer) != FooterSize) return false;
        var magic = Encoding.ASCII.GetString(footer.Slice(LengthFieldSize, MagicLength));
        if (!string.Equals(magic, Magic, StringComparison.Ordinal)) return false;
        zipLength = BitConverter.ToInt64(footer.Slice(0, LengthFieldSize));
        if (zipLength <= 0 || zipLength > stream.Length - FooterSize) return false;
        zipOffset = stream.Length - FooterSize - zipLength;
        return zipOffset > 0;
    }
}
