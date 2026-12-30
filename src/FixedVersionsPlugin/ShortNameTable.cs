using System.Xml;

namespace Yextly.Vardhall.FixedVersionsPlugin;

/// <summary>Refuses XML with very many or very long names. The reader keeps each name until the end. The files of Canonical have about 70 of them.</summary>
internal sealed class ShortNameTable : NameTable
{
    private const int MostCharacters = 1_000_000;

    private int _characters;

    public override string Add(char[] key, int start, int len) => Get(key, start, len) ?? Count(base.Add(key, start, len));

    public override string Add(string key) => Get(key) ?? Count(base.Add(key));

    private string Count(string name)
    {
        _characters += name.Length + 1;
        return _characters <= MostCharacters ? name : throw new XmlException("It has too many names.");
    }
}
