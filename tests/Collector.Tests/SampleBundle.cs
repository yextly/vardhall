using System.Security.Cryptography;
using System.Text;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Writes a small file with the layout of a .NET single-file executable.</summary>
internal static class SampleBundle
{
    private const long HeaderOffsetPosition = 4;

    public static byte[] Create(params (string Path, string Content)[] files)
    {
        return Create(files.Length, 0, files);
    }

    public static byte[] Create(int declaredCount, long offsetError, params (string Path, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);

        writer.Write("\u007fELF"u8);
        writer.Write(0L);
        writer.Write(SHA256.HashData(".net core bundle\n"u8));

        var entries = new List<(string Path, long Offset, long Size)>();
        foreach (var (path, content) in files)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            entries.Add((path, stream.Position, bytes.Length));
            writer.Write(bytes);
        }

        var headerOffset = stream.Position;
        writer.Write(6u);
        writer.Write(0u);
        writer.Write(declaredCount);
        writer.Write("sample");
        writer.Write(new byte[5 * sizeof(long)]);

        foreach (var (path, offset, size) in entries)
        {
            writer.Write(offset + offsetError);
            writer.Write(size);
            writer.Write(0L);
            writer.Write((byte)1);
            writer.Write(path);
        }

        stream.Position = HeaderOffsetPosition;
        writer.Write(headerOffset);

        return stream.ToArray();
    }
}
