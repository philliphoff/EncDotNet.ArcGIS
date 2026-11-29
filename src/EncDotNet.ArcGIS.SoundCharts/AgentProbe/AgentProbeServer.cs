#if DEBUG
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Events;
using EncDotNet.SoundCharts.Logging;

namespace EncDotNet.SoundCharts.AgentProbe;

/// <summary>
/// Debug builds only: a localhost JSON endpoint that lets an agent read
/// SoundCharts state the UI doesn't show and run actions without dialogs,
/// alongside <c>tools/pro-driver.psm1</c>, which drives Pro's UI from
/// outside through UI Automation. On only when <see cref="PortVariable"/>
/// names a port.
/// </summary>
/// <remarks>
/// <para>
/// <c>GET /status</c> says whether Pro is ready; <c>GET /state</c> describes
/// the project, the active map view and every layer
/// (<see cref="AgentProbeState"/>); <c>POST /actions/{name}</c> runs one of
/// <see cref="AgentProbeActions"/> with a JSON body. Requests run on Pro's
/// UI thread, which keeps pumping while a modal dialog is open.
/// </para>
/// <para>
/// It listens on <c>http://localhost:{port}/</c> only, which needs no URL
/// reservation, and is never compiled into Release builds.
/// </para>
/// </remarks>
internal static class AgentProbeServer
{
    /// <summary>The environment variable naming the port to listen on.</summary>
    public const string PortVariable = "SOUNDCHARTS_AGENT_PROBE_PORT";

    /// <summary>The options every response is written with.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static HttpListener? _listener;
    private static volatile bool _ready;

    /// <summary>Gets whether Pro raised <see cref="ApplicationReadyEvent"/>.</summary>
    public static bool IsReady => _ready;

    /// <summary>Starts listening when <see cref="PortVariable"/> is set. Called from the module's <c>Initialize</c>.</summary>
    public static void StartIfRequested()
    {
        if (Environment.GetEnvironmentVariable(PortVariable) is not { Length: > 0 } text)
        {
            return;
        }

        if (!int.TryParse(text, out var port) || port is < 1 or > 65535)
        {
            AddInLog.Write(LogLevel.Error, $"Agent probe: {PortVariable} isn't a port: \"{text}\".");
            return;
        }

        ApplicationReadyEvent.Subscribe(_ =>
        {
            _ready = true;
            AddInLog.Write("Agent probe: ArcGIS Pro is ready.");
        });

        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            _listener = listener;
            _ = Task.Run(() => ListenAsync(listener));
            AddInLog.Write($"Agent probe: listening on http://localhost:{port}/.");
        }
        catch (Exception ex)
        {
            AddInLog.Write(LogLevel.Error, $"Agent probe: listening on port {port} failed: {ex.Message}");
        }
    }

    private static async Task ListenAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private static async Task HandleAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var path = request.Url?.AbsolutePath.TrimEnd('/') ?? string.Empty;
        int status;
        object body;
        try
        {
            (status, body) = (request.HttpMethod, path) switch
            {
                ("GET", "/status") => (200, (object)new { ready = _ready, about = AboutInfo.Collect().ToSingleLine() }),
                ("GET", "/state") => (200, await OnUiThreadAsync(AgentProbeState.CaptureAsync)),
                ("GET", "/actions") => (200, AgentProbeActions.Names),
                ("POST", var p) when p.StartsWith("/actions/", StringComparison.Ordinal) =>
                    (200, await RunActionAsync(p["/actions/".Length..], await ReadBodyAsync(request))),
                _ => (404, new { error = $"No {request.HttpMethod} {path}. Try GET /status, GET /state, GET /actions or POST /actions/{{name}}." }),
            };
        }
        catch (AgentProbeException ex)
        {
            (status, body) = (400, new { error = ex.Message });
        }
        catch (Exception ex)
        {
            AddInLog.Write(LogLevel.Error, $"Agent probe: {request.HttpMethod} {path} failed: {ex}");
            (status, body) = (500, new { error = ex.Message, exception = ex.ToString() });
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, JsonOptions));
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            // The client went away.
        }
    }

    private static async Task<object> RunActionAsync(string name, JsonElement arguments)
    {
        AddInLog.Write(LogLevel.Debug, $"Agent probe: {name} {arguments}");
        return await OnUiThreadAsync(() => AgentProbeActions.RunAsync(name, arguments));
    }

    private static async Task<JsonElement> ReadBodyAsync(HttpListenerRequest request)
    {
        using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
        var text = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new AgentProbeException($"The body isn't JSON: {ex.Message}");
        }
    }

    /// <summary>Runs <paramref name="work"/> on Pro's UI thread, as a button's handler would.</summary>
    private static async Task<T> OnUiThreadAsync<T>(Func<Task<T>> work) =>
        await await FrameworkApplication.Current.Dispatcher.InvokeAsync(work).Task;
}
#endif
