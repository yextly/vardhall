using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Yextly.Vardhall.Collector.DotNet;

/// <summary>
/// Reads the files inside a .NET single-file executable. The layout is defined by Manifest.cs and FileEntry.cs of
/// Microsoft.NET.HostModel, in the dotnet/runtime repository.
/// </summary>
internal static class SingleFileBundle
{
    private const int CompressionSince = 6;

    // Offset, size, type and an empty path
    private const int MinimumEntryLength = (2 * sizeof(long)) + 2;

    // The host stores the offset of the bundle header right before this marker
    private static readonly byte[] _marker = SHA256.HashData(".net core bundle\n"u8);

    /// <returns>The files, or null when the file is not a single-file executable.</returns>
    public static IReadOnlyList<PublishedFile>? TryRead(string fileName)
    {
        using var stream = File.OpenRead(fileName);

        var headerOffset = FindHeaderOffset(stream);
        if (headerOffset == null)
        {
            return null;
        }

        try
        {
            return ReadEntries(fileName, stream, headerOffset.Value);
        }
        catch (Exception ex) when (ex is EndOfStreamException or FormatException)
        {
            throw CreateDamagedException(fileName, ex);
        }
    }

    private static CollectionException CreateDamagedException(string fileName, Exception? innerException = null)
    {
        var message = $"\"{fileName}\" is a damaged single-file executable.";
        return innerException == null ? new CollectionException(message) : new CollectionException(message, innerException);
    }

    private static long? FindHeaderOffset(FileStream stream)
    {
        const int prefix = sizeof(long);
        var overlap = prefix + _marker.Length - 1;
        var buffer = new byte[1024 * 1024];
        var kept = 0;

        while (true)
        {
            var read = stream.ReadAtLeast(buffer.AsSpan(kept), 1, throwOnEndOfStream: false);
            if (read == 0)
            {
                return null;
            }

            var window = buffer.AsSpan(0, kept + read);
            var start = 0;
            int index;

            while ((index = window[start..].IndexOf(_marker)) >= 0)
            {
                var position = start + index;
                if (position >= prefix)
                {
                    var offset = BitConverter.ToInt64(window.Slice(position - prefix, prefix));

                    // Every host has the marker. The offset is zero when nothing was bundled into it.
                    if ((offset > 0) && (offset < stream.Length))
                    {
                        return offset;
                    }
                }

                start = position + 1;
            }

            kept = Math.Min(overlap, window.Length);
            window[^kept..].CopyTo(buffer);
        }
    }

    private static List<PublishedFile> ReadEntries(string fileName, FileStream stream, long headerOffset)
    {
        stream.Position = headerOffset;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var major = reader.ReadUInt32();
        _ = reader.ReadUInt32();
        var count = reader.ReadInt32();

        if (major is not (2 or CompressionSince))
        {
            throw new CollectionException($"\"{fileName}\" uses version {major} of the single-file format, which is not supported.");
        }

        if ((count <= 0) || (count > (stream.Length / MinimumEntryLength)))
        {
            throw CreateDamagedException(fileName);
        }

        _ = reader.ReadString();

        // Locations of deps.json and runtimeconfig.json, and the flags. The entries below repeat the locations.
        _ = reader.ReadBytes(5 * sizeof(long));

        var files = new List<PublishedFile>(count);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var offset = reader.ReadInt64();
            var size = reader.ReadInt64();
            var compressedSize = major >= CompressionSince ? reader.ReadInt64() : 0;
            _ = reader.ReadByte();
            var path = reader.ReadString().Replace('\\', '/');

            var storedSize = compressedSize == 0 ? size : compressedSize;
            if ((offset < 0) || (size < 0) || (storedSize < 0) || (storedSize > Array.MaxLength) || (offset > (stream.Length - storedSize)) || !paths.Add(path))
            {
                throw CreateDamagedException(fileName);
            }

            files.Add(new PublishedFile
            {
                Path = path,
                DiskFileName = null,
                Open = () => OpenEntry(fileName, offset, size, compressedSize),
            });
        }

        return files;
    }

    private static MemoryStream OpenEntry(string fileName, long offset, long size, long compressedSize)
    {
        using var stream = File.OpenRead(fileName);
        stream.Position = offset;

        var stored = new byte[compressedSize > 0 ? compressedSize : size];
        stream.ReadExactly(stored);

        if (compressedSize == 0)
        {
            return new MemoryStream(stored);
        }

        try
        {
            return Decompress(fileName, stored, size);
        }
        catch (InvalidDataException ex)
        {
            throw CreateDamagedException(fileName, ex);
        }
    }

    // Stops at the declared size, so a crafted file cannot fill the memory
    private static MemoryStream Decompress(string fileName, byte[] stored, long size)
    {
        using var deflate = new DeflateStream(new MemoryStream(stored), CompressionMode.Decompress);
        var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;

        while ((read = deflate.Read(buffer)) > 0)
        {
            if ((content.Length + read) > size)
            {
                throw CreateDamagedException(fileName);
            }

            content.Write(buffer, 0, read);
        }

        if (content.Length != size)
        {
            throw CreateDamagedException(fileName);
        }

        content.Position = 0;
        return content;
    }
}
