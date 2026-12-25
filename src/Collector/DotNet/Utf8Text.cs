namespace Yextly.Vardhall.Collector.DotNet;

internal static class Utf8Text
{
    public static ReadOnlyMemory<byte> WithoutByteOrderMark(byte[] content)
    {
        return content.AsSpan().StartsWith("\uFEFF"u8) ? content.AsMemory(3) : content;
    }
}
