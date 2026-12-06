using System.Globalization;
using System.IO;
using ArcGIS.Core.CIM;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.Exceptions;
using ArcGIS.Core.Events;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Editing.Events;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using ArcGIS.Desktop.Mapping.Events;
using EncDotNet.SoundCharts.Logging;
using EncDotNet.SoundCharts.Resources;

namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// NIS previews: an S-57 Nautical Information System read through Pro's
/// geodatabase API, translated in-process to S-57 cells, and drawn as a
/// SoundCharts chart in a map of its own, in a view linked to the one the
/// NIS is edited in. After each edit to the NIS (unsaved edits, undo and
/// redo included), the preview rebuilds its cells and restarts its chart
/// server, so the chart follows the edits. The features selected in the
/// editing view are drawn over the chart (<see cref="NisSelectionOverlay"/>).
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

    /// <summary>How long after a selection change the overlay is redrawn, so a burst of changes draws once.</summary>
    private static readonly TimeSpan OverlayDelay = TimeSpan.FromMilliseconds(200);

    private readonly object _gate = new();
    private readonly Dictionary<string, Preview> _previews = new(StringComparer.Ordinal);
    private SubscriptionToken? _editsSubscription;
    private SubscriptionToken? _selectionSubscription;

    private NisPreviewManager()
    {
    }

    /// <summary>Gets the manager.</summary>
    public static NisPreviewManager Instance { get; } = new();

#if DEBUG
    /// <summary>Describes each preview for the agent probe: its key, its map, its source map and how many selected shapes its overlay draws.</summary>
    internal IReadOnlyList<(string Key, string? MapUri, string? SourceMapUri, int Overlays)> Describe()
    {
        lock (_gate)
        {
            return [.. _previews.Values.Select(p => (p.Key, p.MapUri, p.SourceMapUri, p.OverlayCount))];
        }
    }
#endif

    /// <summary>
    /// Previews the NIS that <paramref name="layer"/> reads: writes its cells,
    /// adds them as a chart to the preview's own map, opens that map in a
    /// view at <paramref name="view"/>'s location and links the two views,
    /// then follows edits.
    /// </summary>
    /// <param name="view">The map view the NIS layer is in.</param>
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
            existing.SourceMapUri = map.URI;
            preview = existing;
        }

        var build = await preview.WriteAsync(source, cancellationToken).ConfigureAwait(true);
        AddInLog.Write($"NIS preview {key}: {build.FeatureCount} feature(s) in {build.Cells.Count} cell(s), written to {preview.Folder}.");
        if (build.Cells.Count == 0)
        {
            throw new NisPreviewException(Strings.Nis_NoCells);
        }

        SubscribeToEvents();
        var previewView = await OpenPreviewViewAsync(preview, view, map).ConfigureAwait(true);
        if (previewView?.Map is not { } previewMap)
        {
            AddInLog.Write(LogLevel.Warning, $"NIS preview {key}: its map view didn't open.");
            return (null, []);
        }

        // The preview view opens at the editing view's camera and the views
        // are linked, so it isn't zoomed to the chart: that would move the
        // editing view too.
        var camera = view.Camera;
        var added = await AddSoundChartsData.AddAsync(previewView, previewMap, [.. build.Cells.Select(c => c.Path)], zoomToNewChart: false).ConfigureAwait(true);
        if (added.Outcome is { IsNewChart: true } && camera is not null)
        {
            // Pro zooms an empty map's view to the first layer added to it,
            // here the whole chart, and the link carries that to the editing
            // view: put the editing view's camera back.
            await previewView.ZoomToAsync(camera, TimeSpan.Zero).ConfigureAwait(true);
        }

        // Features already selected when the preview starts.
        preview.ScheduleOverlay();
        return added;
    }

    /// <summary>
    /// Opens the preview's map in a view, creating the map when the project
    /// has none for this preview, and links the views. A view that is
    /// already open is activated rather than opened again.
    /// </summary>
    /// <param name="preview">The preview.</param>
    /// <param name="source">The view the NIS is edited in.</param>
    /// <param name="sourceMap">That view's map.</param>
    /// <returns>The preview's map view, or <see langword="null"/> when it didn't open.</returns>
    private static async Task<MapView?> OpenPreviewViewAsync(Preview preview, MapView source, Map sourceMap)
    {
        var name = string.Format(CultureInfo.CurrentCulture, Strings.Nis_MapName, NisPreviewNames.DisplayName(preview.Key));
        var (previewMap, created) = await QueuedTask.Run(() =>
        {
            if (FindMap(preview.MapUri, name) is { } existing)
            {
                return (existing, false);
            }

            var map = MapFactory.Instance.CreateMap(name, MapType.Map, MapViewingMode.Map, Basemap.None);
            if (sourceMap.SpatialReference is { } spatialReference)
            {
                // The same spatial reference, so the linked views line up.
                map.SetSpatialReference(spatialReference);
            }

            return (map, true);
        });
        preview.MapUri = previewMap.URI;
        if (created)
        {
            AddInLog.Write($"NIS preview {preview.Key}: created the map \"{name}\".");
        }

        MapView? previewView;
        if (previewMap.GetMapPanes().FirstOrDefault() is { } open)
        {
            (open as Pane)?.Activate();
            previewView = open.MapView;
        }
        else
        {
            var pane = await FrameworkApplication.Panes.CreateMapPaneAsync(previewMap, source.Camera, MapViewingMode.Map, null);
            previewView = pane?.MapView;
        }

        LinkViews();
        return previewView;
    }

    /// <summary>
    /// Finds the preview's map in the project: by the URI it had in this
    /// session, else by name (a project saved with a preview and opened
    /// again). Call on the MCT.
    /// </summary>
    private static Map? FindMap(string? uri, string name)
    {
        var maps = ProjectMaps();
        return maps.FirstOrDefault(m => uri is not null && string.Equals(m.URI, uri, StringComparison.Ordinal))
            ?? maps.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));
    }

    /// <summary>Finds a map of the project by its URI. Call on the MCT.</summary>
    private static Map? FindMap(string? uri) =>
        uri is null ? null : ProjectMaps().FirstOrDefault(m => string.Equals(m.URI, uri, StringComparison.Ordinal));

    /// <summary>Gets the project's 2D maps. Call on the MCT.</summary>
    private static List<Map> ProjectMaps() =>
        Project.Current?.GetItems<MapProjectItem>()
            .Where(i => i.MapType == MapType.Map)
            .Select(i => i.GetMap())
            .OfType<Map>()
            .ToList() ?? [];

    /// <summary>
    /// Links Pro's views by center and scale, unless the user already linked
    /// them some way. Linking applies to every view, as Pro's own
    /// <b>Link Views</b> does; the user turns it off there.
    /// </summary>
    private static void LinkViews()
    {
        if (MapView.LinkMode == LinkMode.None)
        {
            MapView.LinkMode = LinkMode.Center | LinkMode.Scale;
            AddInLog.Write("NIS preview: linked the map views by center and scale.");
        }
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
        string? versionName = null;
        try
        {
            if (geodatabase.IsVersioningSupported())
            {
                using var versions = geodatabase.GetVersionManager();
                using var version = versions.GetCurrentVersion();
                versionName = version.GetName();
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or GeodatabaseException)
        {
            // Not versioned after all: the connection is the key.
        }

        return NisPreviewNames.Key(geodatabase.GetConnectionString(), versionName);
    }

    private void SubscribeToEvents()
    {
        lock (_gate)
        {
            _editsSubscription ??= EditCompletedEvent.Subscribe(OnEditCompletedAsync);
            _selectionSubscription ??= MapSelectionChangedEvent.Subscribe(OnSelectionChanged);
        }
    }

    private void OnSelectionChanged(MapSelectionChangedEventArgs args)
    {
        try
        {
            if (args.Map?.URI is not { } uri)
            {
                return;
            }

            List<Preview> previews;
            lock (_gate)
            {
                previews = [.. _previews.Values.Where(p => string.Equals(p.SourceMapUri, uri, StringComparison.Ordinal))];
            }

            foreach (var preview in previews)
            {
                preview.ScheduleOverlay();
            }
        }
        catch (Exception ex)
        {
            // The boundary with Pro's event: log rather than let it reach Pro.
            AddInLog.Write(LogLevel.Error, $"NIS preview: following a selection change failed: {ex}");
        }
    }

    private async Task OnEditCompletedAsync(EditCompletedEventArgs args)
    {
        try
        {
            var members = (args.Members ?? []).Concat(args.InvalidateAllMembers ?? []).ToList();
            var reach = NisEditScope.Of(NisEditScope.KindOf(args.CompletedType.ToString()), members.Count, args.Invalidated);
            if (reach == NisEditReach.None)
            {
                // A save or a refresh: nothing Pro reads changed.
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

            AddInLog.Write(
                LogLevel.Debug,
                $"NIS preview: edit completed ({args.CompletedType}; {members.Count} member(s); invalidated {args.Invalidated}); "
                + $"rebuilding {(reach == NisEditReach.All ? "every preview" : "the edited geodatabases' previews")}.");

            // Which previews the edit touched: the keys of the edited members'
            // geodatabases, or every preview when Pro doesn't say.
            var edited = await QueuedTask.Run(() =>
            {
                if (reach == NisEditReach.All)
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

                // An edit can move or delete selected features: Pro's view
                // shows that at once, and so does the overlay.
                preview.ScheduleOverlay();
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
        private readonly NisSelectionOverlay _overlay = new();
        private CancellationTokenSource? _pending;
        private CancellationTokenSource? _pendingOverlay;

        public string Key { get; } = key;

        public string Folder { get; } = folder;

        public DateOnly IssueDate { get; } = issueDate;

        public FeatureLayer? Layer { get; set; }

        /// <summary>Gets or sets the URI of the preview's map, once it has one.</summary>
        public string? MapUri { get; set; }

        /// <summary>Gets or sets the URI of the map the preview was started from: the one whose selection is drawn.</summary>
        public string? SourceMapUri { get; set; }

        /// <summary>Gets how many selected shapes the overlay draws now.</summary>
        public int OverlayCount => _overlay.Count;

        /// <summary>Redraws the selection overlay shortly, once a burst of changes ends.</summary>
        public void ScheduleOverlay()
        {
            var next = new CancellationTokenSource();
            Interlocked.Exchange(ref _pendingOverlay, next)?.Cancel();
            _ = RefreshOverlayAsync(next.Token);
        }

        /// <summary>
        /// Draws the features selected in the source map, from layers of this
        /// preview's NIS, over the chart in the preview's view; clears the
        /// overlay when either map or the view is gone.
        /// </summary>
        private async Task RefreshOverlayAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(OverlayDelay, cancellationToken).ConfigureAwait(false);
                var previewMap = await QueuedTask.Run(() => FindMap(MapUri)).ConfigureAwait(false);

                // Panes belong to the UI thread.
                var view = previewMap is null || FrameworkApplication.Current is not { } app
                    ? null
                    : await app.Dispatcher.InvokeAsync(() => previewMap.GetMapPanes().FirstOrDefault()?.MapView);
                cancellationToken.ThrowIfCancellationRequested();

                await QueuedTask.Run(() =>
                {
                    if (view?.Map?.SpatialReference is not { } spatialReference || FindMap(SourceMapUri) is not { } source)
                    {
                        _overlay.ClearOnMct();
                        return;
                    }

                    var layers = source.GetLayersAsFlattenedList()
                        .OfType<FeatureLayer>()
                        .Where(l => l.SelectionCount > 0 && IsOfThisNis(l))
                        .ToList();
                    var (take, omitted) = NisSelectionLimit.Allot([.. layers.Select(l => l.SelectionCount)], NisSelectionLimit.MaxFeatures);
                    var shapes = new List<Geometry>();
                    for (var i = 0; i < layers.Count; i++)
                    {
                        ReadShapes(layers[i], take[i], spatialReference, shapes);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    _overlay.ShowOnMct(view, shapes);
                    if (omitted > 0)
                    {
                        AddInLog.Write(LogLevel.Debug, $"NIS preview {Key}: drew {shapes.Count} selected feature(s) over the chart and left {omitted} out.");
                    }
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A later change scheduled another redraw.
            }
            catch (Exception ex)
            {
                AddInLog.Write(LogLevel.Error, $"NIS preview {Key}: drawing the selection failed: {ex}");
            }
        }

        /// <summary>Whether a layer reads this preview's NIS. Call on the MCT.</summary>
        private bool IsOfThisNis(FeatureLayer layer)
        {
            try
            {
                using var geodatabase = GeodatabaseOf(layer);
                return geodatabase is not null && string.Equals(KeyOf(geodatabase), Key, StringComparison.Ordinal);
            }
            catch (GeodatabaseException)
            {
                // A layer whose data can't be opened isn't drawn.
                return false;
            }
        }

        /// <summary>Adds up to <paramref name="count"/> of a layer's selected shapes, projected. Call on the MCT.</summary>
        private static void ReadShapes(FeatureLayer layer, long count, SpatialReference spatialReference, List<Geometry> shapes)
        {
            if (count <= 0)
            {
                return;
            }

            using var selection = layer.GetSelection();
            using var cursor = selection.Search(null, false);
            long read = 0;
            while (read < count && cursor.MoveNext())
            {
                using var row = cursor.Current;
                if (row is Feature feature && feature.GetShape() is { IsEmpty: false } shape)
                {
                    shapes.Add(GeometryEngine.Instance.Project(shape, spatialReference));
                    read++;
                }
            }
        }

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
