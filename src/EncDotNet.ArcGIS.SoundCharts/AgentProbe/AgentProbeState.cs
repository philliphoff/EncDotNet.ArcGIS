#if DEBUG
using ArcGIS.Core.CIM;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using EncDotNet.SoundCharts.ChartLayers;
using EncDotNet.SoundCharts.MapTime;

namespace EncDotNet.SoundCharts.AgentProbe;

/// <summary>
/// What <c>GET /state</c> answers: the project, the active map view and
/// each layer of its map, with the SoundCharts state the UI doesn't show,
/// such as each chart layer's server and WMTS <c>Time</c>.
/// </summary>
internal static class AgentProbeState
{
    /// <summary>Describes Pro now. Runs on the UI thread; reads layers on the MCT.</summary>
    public static async Task<object> CaptureAsync()
    {
        var view = MapView.Active;
        var project = Project.Current;

        // Panes belong to the UI thread; their views are read on the MCT.
        var views = FrameworkApplication.Panes.OfType<IMapPane>().Select(p => p.MapView).OfType<MapView>().ToList();
        var described = await QueuedTask.Run(() => new
        {
            ready = AgentProbeServer.IsReady,
            project = project is null ? null : new { name = project.Name, path = project.URI, isDirty = project.IsDirty },
            maps = project?.GetItems<MapProjectItem>().Select(m => m.Name).ToList(),
            mapView = view is null ? null : DescribeView(view),
            mapViews = views.Select(DescribeView).ToList(),
            linkMode = MapView.LinkMode.ToString(),
            nisPreviews = Nis.NisPreviewManager.Instance.Describe()
                .Select(p => new { key = p.Key, mapUri = p.MapUri, sourceMapUri = p.SourceMapUri, overlays = p.Overlays })
                .ToList(),
            layers = view?.Map is { } map ? map.GetLayersAsFlattenedList().Select(DescribeLayer).ToList() : null,
            timeLayers = view?.Map is { } timeMap
                ? MapTimeController.Instance.Statuses(timeMap).Select(s => new
                {
                    name = s.Name,
                    hasData = s.Status?.HasData,
                    step = s.Status?.Step,
                    nearest = s.Status?.Nearest,
                }).ToList()
                : null,
            settings = SoundChartsSession.Settings.Effective,
        });
        return described;
    }

    /// <summary>Describes a map view. Runs on the MCT.</summary>
    private static object DescribeView(MapView view)
    {
        var extent = view.Extent;
        var time = view.Time;
        return new
        {
            map = view.Map?.Name,
            mapUri = view.Map?.URI,
            // A view Pro restored in a tab that hasn't been shown has no camera yet.
            scale = view.Camera is { } camera ? Math.Round(camera.Scale) : (double?)null,
            center = view.Camera is { } c ? new { x = c.X, y = c.Y } : null,
            isActive = view == MapView.Active,
            extent = extent is null ? null : new
            {
                xmin = extent.XMin,
                ymin = extent.YMin,
                xmax = extent.XMax,
                ymax = extent.YMax,
                wkid = extent.SpatialReference?.Wkid,
            },
            time = time is null ? null : new { start = time.Start, end = time.End },
        };
    }

    /// <summary>Describes a layer, and its SoundCharts marker and chart server when it has one. Runs on the MCT.</summary>
    private static object DescribeLayer(Layer layer)
    {
        var definition = layer.GetDefinition();
        var raw = definition?.CustomProperties?.FirstOrDefault(p => p.Key == ChartLayerMarker.PropertyKey)?.Value;
        var marker = ChartLayerMarker.TryParse(raw);
        var server = ChartLayerManager.Instance.ServerOf(layer.URI);
        var connection = (definition as CIMTiledServiceLayer)?.ServiceConnection as CIMWMTSServiceConnection;
        return new
        {
            name = layer.Name,
            uri = layer.URI,
            type = layer.GetType().Name,
            visible = layer.IsVisible,
            connectionStatus = layer.ConnectionStatus.ToString(),
            soundCharts = marker is null
                ? (raw is null ? null : (object)new { marker = raw })
                : new
                {
                    role = marker.IsGroup ? "group" : marker.IsCoverage ? "coverage" : "layer",
                    kind = marker.Kind,
                    datasets = marker.Datasets.Select(d => new { d.Name, d.Product, d.Path }).ToList(),
                    inputs = marker.IsGroup ? marker.Inputs : null,
                },
            server = server is null ? null : new
            {
                state = server.State,
                endpoint = server.Endpoint?.ToString(),
                processId = server.ProcessId,
                renderKey = server.RenderKey,
                starts = server.StartCount,
                failure = server.FailureReason,
            },
            wmts = connection is null ? null : new
            {
                capabilities = (connection.ServerConnection as CIMInternetServerConnectionBase)?.URL,
                layerName = connection.LayerName,
                style = connection.Style,
                time = connection.Dimensions is { } dimensions && dimensions.TryGetValue(LayerTime.DimensionName, out var t) ? t?.ToString() : null,
                templateUrl = connection.TemplateUrl,
            },
        };
    }
}
#endif
