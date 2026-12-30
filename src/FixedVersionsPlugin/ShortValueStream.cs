using System.Xml;

namespace Yextly.Vardhall.FixedVersionsPlugin;

/// <summary>Refuses XML with a very long value. The reader keeps each value in memory as a whole, so a small packed file could take gigabytes.</summary>
/// <remarks>Comments, CDATA sections and instructions are refused too, because they can contain any number of "&lt;". The files of Canonical have none.</remarks>
/// <param name="inner">The unpacked XML, in UTF-8. It is closed together with this.</param>
internal sealed class ShortValueStream(Stream inner) : Stream
{
    /// <summary>In bytes, from one "&lt;" to the next. The longest in the files for 22.04 and 24.04 had 65 thousand on 2026-12-30.</summary>
    public const int LongestValue = 1024 * 1024;

    private int _length;

    private bool _isAfterStart;

    private bool _hasElement;

    private bool _isDeclaration;

    private int _matched;

    /// <summary>The reader checks what comes after it. Any other instruction could contain more.</summary>
    private static ReadOnlySpan<byte> Declaration => "?xml "u8;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = inner.Read(buffer, offset, count);
        var rest = buffer.AsSpan(offset, read);
        while (!rest.IsEmpty)
        {
            // The "<" can be the last byte of the part before
            if (_isAfterStart)
            {
                if ((rest[0] == (byte)'!') || ((rest[0] == (byte)'?') && _hasElement))
                {
                    throw new XmlException("It has a comment, a CDATA section, an instruction or a definition of its type.");
                }

                _isDeclaration = rest[0] == (byte)'?';
                _hasElement = true;
            }

            CheckDeclaration(rest);
            var next = rest.IndexOf((byte)'<');
            _isAfterStart = next >= 0;
            Add(next >= 0 ? next : rest.Length);
            if (next < 0)
            {
                break;
            }

            _length = 0;
            rest = rest[(next + 1)..];
        }

        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    // Its bytes can come in different parts
    private void CheckDeclaration(ReadOnlySpan<byte> part)
    {
        for (var i = 0; _isDeclaration && (i < part.Length); i++)
        {
            if (part[i] != Declaration[_matched++])
            {
                throw new XmlException("It starts with another instruction.");
            }

            _isDeclaration = _matched < Declaration.Length;
        }
    }

    private void Add(int count)
    {
        _length += count;
        if (_length > LongestValue)
        {
            throw new XmlException("One value in it is too long.");
        }
    }
}
