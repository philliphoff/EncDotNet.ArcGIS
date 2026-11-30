using System.Globalization;
using System.IO;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.Exceptions;
using ArcGIS.Core.Events;
using ArcGIS.Desktop.Editing.Events;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using EncDotNet.SoundCharts.Logging;
using EncDotNet.SoundCharts.Resources;

namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// NIS previews: an S-57 Nautical Information System read through Pro's
/// geodatabase API, translated in-process to S-57 cells, and drawn as a
/// SoundCharts chart. After each edit to the NIS (unsaved edits, undo and
/// redo included), the preview rebuilds its cells and restarts its chart
/// server, so the chart follows the edits.
/// </summary>
/// <remarks>
/// A preview is keyed by its geodatabase's connection and version and reads
/// through the layer it was started from. It follows edits while Pro runs;
/// a project reopened later draws the cells as last written, until the
/// preview is started again.
/// </remarks>
internal sealed class NisPreviewManager
{
    /// <summary>How long after the last edit a rebuild starts, so a burst of edits rebuilds once.</summary>
    private static readonly TimeSpan RebuildDelay = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, Preview> _previews = new(StringComparer.Ordinal);
    private SubscriptionToken? _editsSubscription;

    private NisPreviewManager()
    {
    }

    /// <summary>Gets the manager.</summary>
    public static NisPreviewManager Instance { get; } = new();

    /// <summary>
    /// Previews the NIS that <paramref name="layer"/> reads: writes its cells
    /// and adds them to <paramref name="view"/>'s map as a chart, then
    /// follows edits.
    /// </summary>
    /// <param name="view">The map view.</param>
    /// <param name="layer">A feature layer of the NIS.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>What was added, and the problems to report.</returns>
    /// <exception cref="NisPreviewException">The layer isn't a NIS layer, or the NIS has no cells.</exception>
    public async Task<(ChartLayerManager.AddOutcome? Outcome, IReadOnlyList<string> Warnings)> StartAsync(
        MapView view,
        FeatureLayer layer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(layer);
        if (view.Map is not { } map)
        {
            return (null, []);
        }

        var (key, source) = await QueuedTask.Run(() =>
        {
            using var geodatabase = GeodatabaseOf(layer)
                ?? throw new NisPreviewException(string.Format(CultureInfo.CurrentCulture, Strings.Nis_NotGeodatabase, layer.Name));
            if (!ProNisReader.IsNis(geodatabase))
            {
                throw new NisPreviewException(string.Format(CultureInfo.CurrentCulture, Strings.Nis_NotNis, layer.Name));
            }

            return (KeyOf(geodatabase), ProNisReader.Read(geodatabase, cancellationToken));
        });

        Preview preview;
        lock (_gate)
        {
            if (!_previews.TryGetValue(key, out var existing))
            {
                existing = new Preview(
                    key,
                    Path.Combine(SoundChartsSession.Folders.NisPreviews, NisPreviewCells.FolderName(key)),
                    DateOnly.FromDateTime(DateTime.UtcNow));
                _previews.Add(key, existing);
            }

            existing.Layer = layer;
            preview = existing;
        }

        var build = await preview.WriteAsync(source, cancellationToken).ConfigureAwait(true);
        AddInLog.Write($"NIS preview {key}: {build.FeatureCount} feature(s) in {build.Cells.Count} cell(s), written to {preview.Folder}.");
        if (build.Cells.Count == 0)
        {
            throw new NisPreviewException(Strings.Nis_NoCells);
        }

        SubscribeToEdits();
        return await AddSoundChartsData.AddAsync(view, map, [.. build.Cells.Select(c => c.Path)]).ConfigureAwait(true);
    }

    /// <summary>Gets the geodatabase a layer reads, or <see langword="null"/>. Call on the MCT.</summary>
    private static Geodatabase? GeodatabaseOf(BasicFeatureLayer layer)
    {
        using var table = layer.GetTable();
        return table?.GetDatastore() as Geodatabase;
    }

    /// <summary>
    /// Gets the key of a geodatabase as Pro reads it: its connection and, for
    /// a versioned one, the current version. Call on the MCT.
    /// </summary>
    private static string KeyOf(Geodatabase geodatabase)
    {
        var key = geodatabase.GetConnectionString();
        try
        {
            if (geodatabase.IsVersioningSupported())
            {
                using var versions = geodatabase.GetVersionManager();
                using var version = versions.GetCurrentVersion();
                key += "|" + version.GetName();
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or GeodatabaseException)
        {
            // Not versioned after all: the connection is the key.
        }

        return key;
    }

    private void SubscribeToEdits()
    {
        lock (_gate)
        {
            _editsSubscription ??= EditCompletedEvent.Subscribe(OnEditCompletedAsync);
        }
    }

    private async Task OnEditCompletedAsync(EditCompletedEventArgs args)
    {
        try
        {
            if (args.CompletedType == EditCompletedType.Save)
            {
                // Saving doesn't change what Pro reads.
                return;
            }

            List<Preview> previews;
            lock (_gate)
            {
                previews = [.. _previews.Values];
            }

            if (previews.Count == 0)
            {
                return;
            }

            // Which previews the edit touched: the keys of the edited members'
            // geodatabases, or every preview when Pro doesn't say.
            var edited = await QueuedTask.Run(() =>
            {
                var members = (args.Members ?? []).Concat(args.InvalidateAllMembers ?? []).ToList();
                if (args.Invalidated || members.Count == 0)
                {
                    return null;
                }

                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in members.OfType<BasicFeatureLayer>())
                {
                    using var geodatabase = GeodatabaseOf(member);
                    if (geodatabase is not null)
                    {
                        keys.Add(KeyOf(geodatabase));
                    }
                }

                foreach (var member in members.OfType<StandaloneTable>())
                {
                    using var table = member.GetTable();
                    if (table?.GetDatastore() is Geodatabase geodatabase)
                    {
                        using (geodatabase)
                        {
                            keys.Add(KeyOf(geodatabase));
                        }
                    }
                }

                return keys;
            });

            foreach (var preview in previews.Where(p => edited is null || edited.Contains(p.Key)))
            {
                preview.ScheduleRebuild();
            }
        }
        catch (Exception ex)
        {
            // The boundary with Pro's event: log rather than let it reach Pro.
            AddInLog.Write(LogLevel.Error, $"NIS preview: reading an edit failed: {ex}");
        }
    }

    private sealed class Preview(string key, string folder, DateOnly issueDate)
    {
        private readonly SemaphoreSlim _writing = new(1, 1);
        private CancellationTokenSource? _pending;

        public string Key { get; } = key;

        public string Folder { get; } = folder;

        public DateOnly IssueDate { get; } = issueDate;

        public FeatureLayer? Layer { get; set; }

        public async Task<EncDotNet.SoundCharts.Nis.NisPreviewBuild> WriteAsync(S100.Datasets.Nis.INisSource source, CancellationToken cancellationToken)
        {
            await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => NisPreviewCells.Write(source, Folder, IssueDate, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
        }

        public void ScheduleRebuild()
        {
            var next = new CancellationTokenSource();
            Interlocked.Exchange(ref _pending, next)?.Cancel();
            _ = RebuildAsync(next.Token);
        }

        private async Task RebuildAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(RebuildDelay, cancellationToken).ConfigureAwait(false);
                if (Layer is not { } layer)
                {
                    return;
                }

                var source = await QueuedTask.Run(() =>
                {
                    using var geodatabase = GeodatabaseOf(layer);
                    return geodatabase is null ? null : ProNisReader.Read(geodatabase, cancellationToken);
                }).ConfigureAwait(false);
                if (source is null)
                {
                    AddInLog.Write(LogLevel.Warning, $"NIS preview {Key}: its layer no longer reads a geodatabase, so the preview stopped following edits.");
                    Layer = null;
                    return;
                }

                var build = await WriteAsync(source, cancellationToken).ConfigureAwait(false);
                if (build.Changed.Count == 0 && build.Removed.Count == 0)
                {
                    AddInLog.Write(LogLevel.Debug, $"NIS preview {Key}: read {build.FeatureCount} feature(s) after an edit; no cell changed.");
                    return;
                }

                AddInLog.Write(
                    $"NIS preview {Key}: read {build.FeatureCount} feature(s) after an edit; {build.Changed.Count} cell(s) changed and {build.Removed.Count} removed; restarting its chart server.");
                foreach (var server in SoundChartsSession.ChartServers.Servers.Where(s => s.Datasets.Sources.Any(d => IsIn(d.Path, Folder))))
                {
                    await server.RestartAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // A later edit scheduled another rebuild.
            }
            catch (Exception ex)
            {
                AddInLog.Write(LogLevel.Error, $"NIS preview {Key}: rebuilding after an edit failed: {ex}");
            }
        }

        private static bool IsIn(string path, string folder)
            => string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A NIS preview can't start, for a reason to show the user.</summary>
/// <param name="message">The reason, localized.</param>
internal sealed class NisPreviewException(string message) : Exception(message);
