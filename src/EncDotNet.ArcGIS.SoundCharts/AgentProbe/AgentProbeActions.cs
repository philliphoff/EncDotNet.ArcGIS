#if DEBUG
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using ArcGIS.Core.CIM;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.PluginDatastore;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;
using ArcGIS.Desktop.Mapping.Events;
using EncDotNet.SoundCharts.Features;
using EncDotNet.SoundCharts.Server;

namespace EncDotNet.SoundCharts.AgentProbe;

/// <summary>
/// What <c>POST /actions/{name}</c> runs: the steps an agent needs that the
/// UI makes slow or unreliable to drive, such as adding data without a file
/// dialog, setting map time exactly, and waiting for chart servers and
/// draws. Everything else, the agent does through the UI. Each runs on the
/// UI thread and returns what it did.
/// </summary>
internal static class AgentProbeActions
{
    private static readonly Dictionary<string, (string Usage, Func<JsonElement, Task<object>> Run)> Actions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["new-map"] = ("{name?} creates a map without a basemap and opens it in the active view", NewMapAsync),
        ["add-data"] = ("{paths: [...]} adds files, exchange sets or folders as Add SoundCharts Data does, without its dialogs", AddDataAsync),
        ["wait-servers"] = ("{timeoutSeconds?} waits until every SoundCharts layer in the active map has a running chart server", WaitServersAsync),
        ["wait-draw"] = ("{timeoutSeconds?, quietMs?} redraws the active view and waits until Pro has finished drawing and started no new pass for quietMs (1000)", WaitDrawAsync),
        ["zoom"] = ("{xmin, ymin, xmax, ymax, wkid?} or {scale} or {layer} frames the active view; wkid defaults to 4326", ZoomAsync),
        ["set-map-time"] = ("{time} sets the active view's map time to an ISO 8601 instant, or clears it when null", SetMapTimeAsync),
        ["export-map"] = ("{path, resolution?} exports the active map view to a PNG, as Pro draws it, whatever covers the window", ExportMapAsync),
        ["execute-command"] = ("{id} runs a DAML command, such as SoundCharts_AboutButton, as its button would", ExecuteCommandAsync),
        ["add-layer"] = ("{path} adds a geodatabase feature class, table or layer file as an ordinary Pro layer", AddLayerAsync),
        ["edit-features"] = ("{layer, where, delete?, attributes?, move?: [dx, dy]} deletes, sets attributes on, or moves (in map units) the layer's features matching where, in one edit operation as an editor would", EditFeaturesAsync),
        ["select-features"] = ("{layer, where?, method?} selects the layer's features matching where (all when absent) in the active map; method is new (default), add, remove or clear", SelectFeaturesAsync),
        ["run-tool"] = ("{tool, parameters: [...]} runs a geoprocessing tool, such as management.CalculateField, as its tool dialog would, and returns its messages", RunToolAsync),
        ["save-project"] = ("{path} saves the project as path (an .aprx), keeping edits unsaved", SaveProjectAsync),
        ["open-project"] = ("{path} opens a saved project (an .aprx) without asking to save the current one", OpenProjectAsync),
        ["activate-view"] = ("{map} makes the open view of the named map the active one", ActivateViewAsync),
        ["preview-nis"] = ("{layer} starts Preview NIS as Chart on the named feature layer of an S-57 NIS, without its dialogs", PreviewNisAsync),
        ["check-features"] = ("{path} opens a dataset through the SoundCharts features plugin datasource and counts and queries each table", CheckFeaturesAsync),
    };

    /// <summary>Gets each action's name and usage, for <c>GET /actions</c>.</summary>
    public static IReadOnlyDictionary<string, string> Names => Actions.ToDictionary(a => a.Key, a => a.Value.Usage);

    /// <summary>Runs the action <paramref name="name"/>.</summary>
    /// <param name="name">The action's name.</param>
    /// <param name="arguments">Its JSON arguments.</param>
    public static Task<object> RunAsync(string name, JsonElement arguments) =>
        Actions.TryGetValue(name, out var action)
            ? action.Run(arguments)
            : throw new AgentProbeException($"No action \"{name}\". Actions: {string.Join(", ", Actions.Keys)}.");

    private static async Task<object> NewMapAsync(JsonElement arguments)
    {
        var name = String(arguments, "name") ?? $"Agent map {DateTime.Now:HHmmss}";
        var map = await QueuedTask.Run(() => MapFactory.Instance.CreateMap(name, MapType.Map, MapViewingMode.Map, Basemap.None));
        await FrameworkApplication.Panes.CreateMapPaneAsync(map);
        await WaitAsync(() => MapView.Active?.Map?.URI == map.URI, TimeSpan.FromSeconds(60), $"the view of {name} to be active");
        return new { map = map.Name, uri = map.URI };
    }

    private static async Task<object> AddDataAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var paths = Strings(arguments, "paths");
        if (paths.Count == 0)
        {
            throw new AgentProbeException("add-data needs {\"paths\": [...]}.");
        }

        var (outcome, warnings) = await AddSoundChartsData.AddAsync(view, view.Map, paths);
        return new
        {
            added = outcome?.DatasetCount ?? 0,
            group = outcome?.GroupName,
            isNewChart = outcome?.IsNewChart,
            failures = outcome?.Failures ?? [],
            warnings,
        };
    }

    private static async Task<object> AddLayerAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var path = String(arguments, "path") ?? throw new AgentProbeException("add-layer needs {\"path\": \"...\"}.");
        var layer = await QueuedTask.Run(() => LayerFactory.Instance.CreateLayer(new Uri(path), view.Map))
            ?? throw new AgentProbeException("Pro made no layer of " + path + ".");
        return new { name = layer.Name, uri = layer.URI };
    }

    private static async Task<object> EditFeaturesAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var layerName = String(arguments, "layer") ?? throw new AgentProbeException("edit-features needs a layer.");
        var where = String(arguments, "where") ?? throw new AgentProbeException("edit-features needs a where clause.");
        var delete = arguments.TryGetProperty("delete", out var d) && d.ValueKind == JsonValueKind.True;
        var attributes = arguments.TryGetProperty("attributes", out var a) && a.ValueKind == JsonValueKind.Object
            ? a.EnumerateObject().ToDictionary(p => p.Name, p => (object?)(p.Value.ValueKind switch
            {
                JsonValueKind.Number => p.Value.GetDouble(),
                JsonValueKind.Null => null,
                _ => p.Value.ToString(),
            }))
            : [];
        var move = arguments.TryGetProperty("move", out var m) && m.ValueKind == JsonValueKind.Array && m.GetArrayLength() == 2
            ? (Dx: m[0].GetDouble(), Dy: m[1].GetDouble())
            : ((double Dx, double Dy)?)null;
        if (!delete && attributes.Count == 0 && move is null)
        {
            throw new AgentProbeException("edit-features needs delete: true, attributes or move: [dx, dy].");
        }

        return await QueuedTask.Run(() =>
        {
            var layer = view.Map.GetLayersAsFlattenedList().OfType<FeatureLayer>()
                .FirstOrDefault(l => string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase))
                ?? throw new AgentProbeException("The active map has no feature layer " + layerName + ".");
            var ids = new List<long>();
            using (var cursor = layer.Search(new QueryFilter { WhereClause = where }))
            {
                while (cursor.MoveNext())
                {
                    using var row = cursor.Current;
                    ids.Add(row.GetObjectID());
                }
            }

            if (ids.Count == 0)
            {
                return (object)new { edited = 0, succeeded = true };
            }

            var operation = new ArcGIS.Desktop.Editing.EditOperation { Name = "Agent probe edit" };
            if (delete)
            {
                operation.Delete(layer, ids);
            }
            else
            {
                foreach (var id in ids)
                {
                    if (attributes.Count > 0)
                    {
                        operation.Modify(layer, id, attributes);
                    }

                    if (move is { } offset)
                    {
                        operation.Move(layer, id, offset.Dx, offset.Dy);
                    }
                }
            }

            var succeeded = operation.Execute();
            return (object)new { edited = ids.Count, succeeded, error = operation.ErrorMessage };
        });
    }

    private static async Task<object> SelectFeaturesAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var layerName = String(arguments, "layer") ?? throw new AgentProbeException("select-features needs a layer.");
        var where = String(arguments, "where");
        var method = String(arguments, "method")?.ToLowerInvariant() ?? "new";
        return await QueuedTask.Run(() =>
        {
            var layer = view.Map.GetLayersAsFlattenedList().OfType<FeatureLayer>()
                .FirstOrDefault(l => string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase))
                ?? throw new AgentProbeException("The active map has no feature layer " + layerName + ".");
            if (method == "clear")
            {
                layer.ClearSelection();
            }
            else
            {
                var combination = method switch
                {
                    "new" => SelectionCombinationMethod.New,
                    "add" => SelectionCombinationMethod.Add,
                    "remove" => SelectionCombinationMethod.Subtract,
                    _ => throw new AgentProbeException("select-features' method is new, add, remove or clear."),
                };
                using var selection = layer.Select(new QueryFilter { WhereClause = where ?? string.Empty }, combination);
            }

            return (object)new { layer = layer.Name, selected = layer.SelectionCount };
        });
    }

    private static async Task<object> RunToolAsync(JsonElement arguments)
    {
        var tool = String(arguments, "tool") ?? throw new AgentProbeException("run-tool needs {\"tool\": \"...\"}.");
        var parameters = Strings(arguments, "parameters");
        var result = await ArcGIS.Desktop.Core.Geoprocessing.Geoprocessing.ExecuteToolAsync(
            tool,
            ArcGIS.Desktop.Core.Geoprocessing.Geoprocessing.MakeValueArray([.. parameters]),
            null,
            null,
            null,
            ArcGIS.Desktop.Core.Geoprocessing.GPExecuteToolFlags.None);
        return new
        {
            failed = result.IsFailed,
            messages = result.Messages.Select(m => m.Text).ToList(),
        };
    }

    private static async Task<object> SaveProjectAsync(JsonElement arguments)
    {
        var path = String(arguments, "path") ?? throw new AgentProbeException("save-project needs {\"path\": \"...\"}.");
        var project = Project.Current ?? throw new AgentProbeException("No project is open.");
        var saved = await project.SaveAsAsync(path);
        return new { saved, path = Project.Current?.URI };
    }

    private static async Task<object> OpenProjectAsync(JsonElement arguments)
    {
        var path = String(arguments, "path") ?? throw new AgentProbeException("open-project needs {\"path\": \"...\"}.");
        if (!System.IO.File.Exists(path))
        {
            throw new AgentProbeException($"No project at {path}.");
        }

        var project = await Project.OpenAsync(path);
        await WaitAsync(() => Project.Current?.URI == project.URI, TimeSpan.FromSeconds(120), $"{path} to open");
        return new
        {
            name = project.Name,
            path = project.URI,
            views = FrameworkApplication.Panes.OfType<IMapPane>().Select(p => p.Caption).ToList(),
        };
    }

    private static async Task<object> ActivateViewAsync(JsonElement arguments)
    {
        var name = String(arguments, "map") ?? throw new AgentProbeException("activate-view needs {\"map\": \"...\"}.");
        var pane = FrameworkApplication.Panes.OfType<IMapPane>()
            .FirstOrDefault(p => string.Equals(p.MapView?.Map?.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new AgentProbeException($"No open view shows the map \"{name}\".");
        ((Pane)pane).Activate();
        await WaitAsync(() => MapView.Active?.Map?.Name == pane.MapView.Map.Name, TimeSpan.FromSeconds(30), $"the view of {name} to be active");
        return new { map = name };
    }

    private static async Task<object> PreviewNisAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var layerName = String(arguments, "layer") ?? throw new AgentProbeException("preview-nis needs {\"layer\": \"...\"}.");
        var layer = await QueuedTask.Run(() => view.Map.GetLayersAsFlattenedList().OfType<FeatureLayer>()
            .FirstOrDefault(l => string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase)))
            ?? throw new AgentProbeException($"The active map has no feature layer \"{layerName}\".");
        try
        {
            var (outcome, warnings) = await Nis.NisPreviewManager.Instance.StartAsync(view, layer);
            return new
            {
                added = outcome?.DatasetCount ?? 0,
                group = outcome?.GroupName,
                isNewChart = outcome?.IsNewChart,
                failures = outcome?.Failures ?? [],
                warnings,
            };
        }
        catch (Nis.NisPreviewException ex)
        {
            throw new AgentProbeException(ex.Message);
        }
    }

    private static async Task<object> WaitServersAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var timeout = Timeout(arguments, 120);
        var watch = Stopwatch.StartNew();
        List<(string Name, ChartServer? Server)> layers = [];
        await WaitAsync(
            async () =>
            {
                layers = await QueuedTask.Run(() => view.Map.GetLayersAsFlattenedList()
                    .Where(l => ChartLayerManager.ReadMarker(l) is { IsGroup: false, Kind: not null })
                    .Select(l => (l.Name, ChartLayerManager.Instance.ServerOf(l.URI)))
                    .ToList());
                return layers.Count > 0 && layers.All(l => l.Server is { State: ChartServerState.Running or ChartServerState.Failed });
            },
            timeout,
            "the chart servers to start");
        return new
        {
            seconds = Math.Round(watch.Elapsed.TotalSeconds, 1),
            layers = layers.Select(l => new { name = l.Name, state = l.Server?.State, failure = l.Server?.FailureReason }),
        };
    }

    /// <summary>
    /// Redraws the view and waits until it has finished drawing and stayed
    /// quiet: Pro raises a DrawComplete for each pass, and WMTS tiles that
    /// arrive late start another, so one DrawComplete isn't the end.
    /// </summary>
    private static async Task<object> WaitDrawAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var timeout = Timeout(arguments, 60);
        var quiet = TimeSpan.FromMilliseconds(Number(arguments, "quietMs") ?? 1000);
        var gate = new Lock();
        var drawing = true;
        var passes = 0;
        var lastChange = Stopwatch.StartNew();
        var started = DrawStartedEvent.Subscribe(args =>
        {
            if (ReferenceEquals(args.MapView, view))
            {
                lock (gate)
                {
                    drawing = true;
                    lastChange.Restart();
                }
            }
        });
        var completed = DrawCompleteEvent.Subscribe(args =>
        {
            if (ReferenceEquals(args.MapView, view))
            {
                lock (gate)
                {
                    drawing = false;
                    passes++;
                    lastChange.Restart();
                }
            }
        });
        var watch = Stopwatch.StartNew();
        try
        {
            await QueuedTask.Run(() => view.Redraw(true));
            await WaitAsync(
                () =>
                {
                    lock (gate)
                    {
                        return passes > 0 && !drawing && lastChange.Elapsed >= quiet;
                    }
                },
                timeout,
                $"{view.Map.Name} to finish drawing");
        }
        finally
        {
            DrawStartedEvent.Unsubscribe(started);
            DrawCompleteEvent.Unsubscribe(completed);
        }

        return new { seconds = Math.Round(watch.Elapsed.TotalSeconds, 1), passes };
    }

    private static async Task<object> ZoomAsync(JsonElement arguments)
    {
        var view = ActiveView();
        if (String(arguments, "layer") is { } layerName)
        {
            var layer = await QueuedTask.Run(() => view.Map.GetLayersAsFlattenedList()
                .FirstOrDefault(l => string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase)))
                ?? throw new AgentProbeException($"The active map has no layer \"{layerName}\".");
            await view.ZoomToAsync(layer, false, TimeSpan.Zero);
        }
        else if (Number(arguments, "scale") is { } scale)
        {
            await QueuedTask.Run(() =>
            {
                var camera = view.Camera;
                camera.Scale = scale;
                view.ZoomTo(camera, TimeSpan.Zero);
            });
        }
        else if (Number(arguments, "xmin") is { } xmin && Number(arguments, "ymin") is { } ymin
            && Number(arguments, "xmax") is { } xmax && Number(arguments, "ymax") is { } ymax)
        {
            var wkid = (int)(Number(arguments, "wkid") ?? 4326);
            await QueuedTask.Run(() =>
            {
                var envelope = EnvelopeBuilderEx.CreateEnvelope(xmin, ymin, xmax, ymax, SpatialReferenceBuilder.CreateSpatialReference(wkid));
                view.ZoomTo(envelope, TimeSpan.Zero);
            });
        }
        else
        {
            throw new AgentProbeException("zoom needs {xmin, ymin, xmax, ymax, wkid?}, {scale} or {layer}.");
        }

        return await QueuedTask.Run(() => new { scale = Math.Round(view.Camera.Scale) });
    }

    private static async Task<object> SetMapTimeAsync(JsonElement arguments)
    {
        var view = ActiveView();
        if (!arguments.TryGetProperty("time", out var value))
        {
            throw new AgentProbeException("set-map-time needs {\"time\": \"2025-12-17T13:00:00Z\"} or {\"time\": null}.");
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            await QueuedTask.Run(() => view.Time = null);
            return new { time = (DateTime?)null };
        }

        if (!DateTime.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time))
        {
            throw new AgentProbeException($"\"{value}\" isn't an ISO 8601 time.");
        }

        await MapTimeController.SetMapTimeAsync(view, time);
        return new { time };
    }

    private static async Task<object> ExportMapAsync(JsonElement arguments)
    {
        var view = ActiveView();
        var path = String(arguments, "path") ?? throw new AgentProbeException("export-map needs {\"path\": \"...png\"}.");
        var png = new PNGFormat
        {
            OutputFileName = System.IO.Path.GetFullPath(path),
            Resolution = (int)(Number(arguments, "resolution") ?? 96),
        };
        if (!png.ValidateOutputFilePath())
        {
            throw new AgentProbeException($"Pro can't write {png.OutputFileName}.");
        }

        await QueuedTask.Run(() => view.Export(png));
        return new { path = png.OutputFileName };
    }

    private static Task<object> ExecuteCommandAsync(JsonElement arguments)
    {
        var id = String(arguments, "id") ?? throw new AgentProbeException("execute-command needs {\"id\": \"<DAML id>\"}.");
        if (FrameworkApplication.GetPlugInWrapper(id) is not ICommand command)
        {
            throw new AgentProbeException($"\"{id}\" isn't a DAML command.");
        }

        if (!command.CanExecute(null))
        {
            throw new AgentProbeException($"\"{id}\" is disabled now.");
        }

        // Not awaited: a command may open a modal dialog, which the agent then drives through the UI.
        _ = FrameworkApplication.Current.Dispatcher.InvokeAsync(() => command.Execute(null));
        return Task.FromResult<object>(new { executed = id });
    }

    private static async Task<object> CheckFeaturesAsync(JsonElement arguments)
    {
        var path = String(arguments, "path") ?? throw new AgentProbeException("check-features needs {\"path\": \"...\"}.");
        return await QueuedTask.Run(() =>
        {
            using var store = new PluginDatastore(new PluginDatasourceConnectionPath(FeatureNames.PluginDatasourceId, new Uri(path)));
            var tables = new List<object>();
            foreach (var name in store.GetTableNames())
            {
                using var table = store.OpenTable(name);
                var count = table.GetCount();
                if (table is not FeatureClass featureClass)
                {
                    tables.Add(new { name, kind = "table", rows = count, fields = table.GetDefinition().GetFields().Count });
                    continue;
                }

                var definition = featureClass.GetDefinition();
                var extent = definition.GetExtent();
                var quarter = EnvelopeBuilderEx.CreateEnvelope(extent.XMin, extent.YMin, extent.Center.X, extent.Center.Y, extent.SpatialReference);
                tables.Add(new
                {
                    name,
                    kind = definition.GetShapeType().ToString(),
                    rows = count,
                    inSouthWestQuarter = featureClass.GetCount(new SpatialQueryFilter { FilterGeometry = quarter, SpatialRelationship = SpatialRelationship.Intersects }),
                    withObjectId = featureClass.GetCount(new QueryFilter { WhereClause = $"{FeatureNames.ObjectIdField} > 0" }),
                    fields = definition.GetFields().Count,
                    spatialReference = definition.GetSpatialReference()?.Name,
                });
            }

            return (object)new { path, tables };
        });
    }

    private static MapView ActiveView() =>
        MapView.Active is { Map: not null } view ? view : throw new AgentProbeException("No map view is active. Run new-map first.");

    private static async Task WaitAsync(Func<bool> condition, TimeSpan timeout, string what) =>
        await WaitAsync(() => Task.FromResult(condition()), timeout, what);

    private static async Task WaitAsync(Func<Task<bool>> condition, TimeSpan timeout, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            if (watch.Elapsed >= timeout)
            {
                throw new AgentProbeException($"Timed out after {timeout.TotalSeconds:0} s waiting for {what}.");
            }

            await Task.Delay(250);
        }
    }

    private static TimeSpan Timeout(JsonElement arguments, double seconds) =>
        TimeSpan.FromSeconds(Number(arguments, "timeoutSeconds") ?? seconds);

    private static string? String(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? Number(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static List<string> Strings(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out var value))
        {
            return String(arguments, "path") is { } single ? [single] : [];
        }

        return value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? string.Empty)]
            : value.ValueKind == JsonValueKind.String ? [value.GetString() ?? string.Empty] : [];
    }
}
#endif
