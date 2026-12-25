using System.Buffers.Binary;

namespace Yextly.Vardhall.Collector.DotNet;

/// <summary>Recognises programs and native libraries by their first bytes, because on Linux a name says nothing.</summary>
internal static class ExecutableHeader
{
    private const int Length = 8;

    // A universal macOS file and a Java class start with the same four bytes. The next four are the number of
    // processor types in the first, and the version in the second, which starts from 45.
    private const uint MaximumUniversalParts = 44;

    public static bool IsPresent(Stream stream)
    {
        Span<byte> header = stackalloc byte[Length];
        header = header[..stream.ReadAtLeast(header, Length, throwOnEndOfStream: false)];

        if (header.StartsWith("MZ"u8) || header.StartsWith("\u007fELF"u8))
        {
            return true;
        }

        if (header.Length < Length)
        {
            return false;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(header) is 0xFEEDFACE or 0xFEEDFACF
            || ((BinaryPrimitives.ReadUInt32BigEndian(header) == 0xCAFEBABE)
                && (BinaryPrimitives.ReadUInt32BigEndian(header[4..]) <= MaximumUniversalParts));
    }
}
