namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// Caps how many selected NIS features a preview draws over its chart, so a
/// large selection (a whole layer, say) doesn't fill Pro's view with
/// thousands of graphics.
/// </summary>
public static class NisSelectionLimit
{
    /// <summary>The most selected features a preview draws.</summary>
    public const int MaxFeatures = 2000;

    /// <summary>
    /// Shares <paramref name="max"/> features among layers in order: each
    /// layer draws all its selected features while the cap allows, and the
    /// layer that reaches it draws only what is left.
    /// </summary>
    /// <param name="counts">The number of selected features in each layer.</param>
    /// <param name="max">The most features to draw in all.</param>
    /// <returns>How many features to draw from each layer, in the same order, and how many are left out.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="max"/> or a count is negative.</exception>
    public static (IReadOnlyList<long> Take, long Omitted) Allot(IReadOnlyList<long> counts, long max)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentOutOfRangeException.ThrowIfNegative(max);

        var take = new long[counts.Count];
        var remaining = max;
        long omitted = 0;
        for (var i = 0; i < counts.Count; i++)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(counts[i], nameof(counts));
            take[i] = Math.Min(counts[i], remaining);
            remaining -= take[i];
            omitted += counts[i] - take[i];
        }

        return (take, omitted);
    }
}
