namespace EncDotNet.SoundCharts.Nis;

/// <summary>What kind of change Pro reported, as its <c>EditCompletedType</c> names it.</summary>
public enum NisEditKind
{
    /// <summary>Pro doesn't say, as when a map view is refreshed.</summary>
    Unknown,

    /// <summary>An edit operation.</summary>
    Operation,

    /// <summary>An undo.</summary>
    Undo,

    /// <summary>A redo.</summary>
    Redo,

    /// <summary>Edits were saved.</summary>
    Save,

    /// <summary>Edits were discarded.</summary>
    Discard,

    /// <summary>A version was reconciled.</summary>
    Reconcile,

    /// <summary>A version was posted.</summary>
    Post,
}

/// <summary>Which NIS previews a completed edit can have changed.</summary>
public enum NisEditReach
{
    /// <summary>None: the data Pro reads is unchanged.</summary>
    None,

    /// <summary>The previews of the geodatabases the edited members read.</summary>
    Members,

    /// <summary>Every preview, because Pro doesn't say what changed.</summary>
    All,
}

/// <summary>
/// Decides which NIS previews to rebuild after Pro reports a completed edit.
/// A map view's <b>Refresh</b> reports a change of unknown kind with no
/// members; it changes no data, and rebuilding every preview for it reads
/// each whole NIS again for nothing.
/// </summary>
public static class NisEditScope
{
    /// <summary>Gets which previews the edit Pro reported can have changed.</summary>
    /// <param name="kind">The kind of change.</param>
    /// <param name="memberCount">How many layers and tables Pro named as edited or invalidated.</param>
    /// <param name="invalidated">Whether Pro said its caches of all data are invalid.</param>
    /// <returns>Which previews to rebuild.</returns>
    public static NisEditReach Of(NisEditKind kind, int memberCount, bool invalidated)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(memberCount);

        if (kind == NisEditKind.Save)
        {
            // Saving doesn't change what Pro reads.
            return NisEditReach.None;
        }

        if (kind == NisEditKind.Unknown && memberCount == 0)
        {
            // A refresh, not an edit.
            return NisEditReach.None;
        }

        return invalidated || memberCount == 0 ? NisEditReach.All : NisEditReach.Members;
    }

    /// <summary>Reads the name of Pro's <c>EditCompletedType</c> as a kind; a name this doesn't know is <see cref="NisEditKind.Unknown"/>.</summary>
    /// <param name="name">The type's name, such as <c>Operation</c>.</param>
    /// <returns>The kind.</returns>
    public static NisEditKind KindOf(string? name) =>
        name is not null && Enum.GetNames<NisEditKind>().Contains(name, StringComparer.Ordinal)
            ? Enum.Parse<NisEditKind>(name)
            : NisEditKind.Unknown;
}
