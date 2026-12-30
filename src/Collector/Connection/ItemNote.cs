namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What somebody has to know about an item.</summary>
internal enum ItemNote
{
    /// <summary>Nothing about it was ever checked.</summary>
    NoSbom,

    /// <summary>It is not checked for new vulnerabilities any more.</summary>
    Inactive,

    /// <summary>No bundle lists applications for this container, and one does for another version of it. Another registry or folder is the same container here.</summary>
    ApplicationsNotKnown,

    /// <summary>The path is a folder, because the entry in the hub has no version.</summary>
    NoVersion,
}
