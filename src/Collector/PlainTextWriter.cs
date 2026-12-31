using System.Text;

namespace Yextly.Vardhall.Collector;

/// <summary>Writes no control characters, but a question mark for each. Names in a file, on the disk or from a server can have them, and a terminal would obey them.</summary>
/// <param name="writer">Receives the text. It is not closed.</param>
/// <param name="keepsLines">Whether one text can have several lines. When not, a line break becomes a space, so a name with one cannot look like a message of its own.</param>
internal sealed class PlainTextWriter(TextWriter writer, bool keepsLines) : TextWriter(writer.FormatProvider)
{
    public override Encoding Encoding => writer.Encoding;

    // The base class writes the end of a line with this too
    public override void Write(char value) => writer.Write(IsPlain(value) || (value == '\r') ? value : '?');

    public override void Write(string? value) => writer.Write(Clean(value));

    public override void WriteLine(string? value) => writer.WriteLine(Clean(value));

    public override void Flush() => writer.Flush();

    // A carriage return alone lets the rest of the line overwrite its start
    private static bool IsPlain(char value) => !char.IsControl(value) || (value is '\n' or '\t');

    private string? Clean(string? text) => text == null ? null
        : keepsLines ? string.Concat(text.Select((x, i) => IsPlain(x) || ((x == '\r') && (i + 1 < text.Length) && (text[i + 1] == '\n')) ? x : '?'))
        : string.Concat(text.ReplaceLineEndings(" ").Select(x => char.IsControl(x) ? '?' : x));
}
