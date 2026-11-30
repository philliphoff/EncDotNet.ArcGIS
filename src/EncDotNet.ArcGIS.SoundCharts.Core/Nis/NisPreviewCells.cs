using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EncDotNet.S100.Datasets.Nis;
using EncDotNet.S57;

namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// Writes a NIS preview's cells: one S-57 base cell per source cell
/// (<c>DSNM</c>) of a NIS, translated by EncDotNet.S100's
/// <see cref="NisToS57Translator"/>, into a folder the chart server serves.
/// </summary>
/// <remarks>
/// A rebuild after an edit rewrites only the cells whose bytes changed, and
/// deletes the cells whose source cell is gone, so the chart server's
/// <c>DataRevision</c> and tile cache change only for what was edited.
/// </remarks>
public static class NisPreviewCells
{
    /// <summary>The extension of a written cell.</summary>
    public const string CellExtension = ".000";

    /// <summary>
    /// Gets the folder name of a NIS's preview: a hash of the key that names
    /// its geodatabase and version, so each one keeps its own cells.
    /// </summary>
    /// <param name="key">The geodatabase's connection and version, as text.</param>
    /// <returns>Sixteen lowercase hexadecimal characters.</returns>
    public static string FolderName(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 8);
    }

    /// <summary>Translates <paramref name="source"/> and writes its cells into <paramref name="folder"/>.</summary>
    /// <param name="source">The NIS.</param>
    /// <param name="folder">The folder; created when missing.</param>
    /// <param name="issueDate">The issue date written into every cell, the same at each rebuild.</param>
    /// <param name="cancellationToken">Stops between cells.</param>
    /// <returns>What was written.</returns>
    public static NisPreviewBuild Write(INisSource source, string folder, DateOnly issueDate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        Directory.CreateDirectory(folder);
        var features = source.GetFeatures(NisQuery.All).ToList();
        var relationships = source.GetRelationships().ToList();

        var cells = new List<NisCellFile>();
        var changed = new List<string>();
        var unknownAttributes = 0;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in features
            .Where(f => !string.IsNullOrEmpty(f.DatasetName))
            .GroupBy(f => f.DatasetName!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = UniqueName(NisToS57Translator.CellNameOf(cell.Key), usedNames);
            var options = new NisToS57Options { DatasetName = cell.Key, CellName = name, IssueDate = issueDate };
            var diagnostics = new NisToS57Diagnostics();
            var document = new NisToS57Translator(options).Translate(new InMemoryNisSource(cell, relationships), diagnostics);
            unknownAttributes += diagnostics.UnknownAttributes.Count;

            var path = Path.Combine(folder, name + CellExtension);
            if (WriteIfChanged(path, S57DocumentWriter.Write(document)))
            {
                changed.Add(path);
            }

            cells.Add(new NisCellFile(cell.Key, path));
        }

        var removed = new List<string>();
        var kept = new HashSet<string>(cells.Select(c => c.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var stale in Directory.EnumerateFiles(folder, "*" + CellExtension).Where(f => !kept.Contains(f)).ToList())
        {
            File.Delete(stale);
            removed.Add(stale);
        }

        return new NisPreviewBuild(cells, changed, removed, features.Count, unknownAttributes);
    }

    // Writes through a temporary file and a move, so a chart server never
    // reads half a cell. Returns false when the file already has these bytes.
    private static bool WriteIfChanged(string path, byte[] bytes)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            return false;
        }

        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
        return true;
    }

    private static string UniqueName(string name, HashSet<string> used)
    {
        var candidate = name;
        for (var i = 2; !used.Add(candidate); i++)
        {
            candidate = string.Create(CultureInfo.InvariantCulture, $"{name}_{i}");
        }

        return candidate;
    }
}

/// <summary>What one <see cref="NisPreviewCells.Write"/> wrote.</summary>
/// <param name="Cells">Every cell of the preview, by source cell.</param>
/// <param name="Changed">The cell files written because their bytes changed or they're new.</param>
/// <param name="Removed">The cell files deleted because their source cell is gone.</param>
/// <param name="FeatureCount">The NIS features read, deleted ones excluded.</param>
/// <param name="UnknownAttributeCount">The distinct fields, summed over cells, that aren't S-57 attributes.</param>
public sealed record NisPreviewBuild(
    IReadOnlyList<NisCellFile> Cells,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Removed,
    int FeatureCount,
    int UnknownAttributeCount);
