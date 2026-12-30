namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What somebody has to know about an item.</summary>
internal enum ItemNote
{
    /// <summary>Nothing about it was ever checked.</summary>
    NoSbom,

    /// <summary>It is not checked for new vulnerabilities any more.</summary>
    Inactive,

    /// <summary>Somebody ended it, so it stays only while something that runs has it inside.</summary>
    Retired,

    /// <summary>The applications of this container are not known, but those of another version of it are. Another registry or folder is the same container here.</summary>
    ApplicationsNotKnown,

    /// <summary>The path is a folder, because the entry in the hub has no version.</summary>
    NoVersion,
}
