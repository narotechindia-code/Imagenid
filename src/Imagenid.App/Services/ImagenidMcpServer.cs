using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;

namespace Imagenid.App.Services;

public sealed record McpToolDefinition(string Name, string Description, string InputSchemaJson);

public sealed class ImagenidMcpServer : IDisposable
{
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly DispatcherQueue _uiQueue;
    private readonly Func<string, JsonElement, Task<object?>> _toolHandler;
    private readonly ConcurrentQueue<string> _recentLogs = new();

    public bool IsRunning => _listener?.IsListening == true;
    public int Port { get; private set; } = 3847;
    public bool RequireAuth { get; set; }
    public string AuthToken { get; set; } = "";
    public int TotalCalls { get; private set; }
    public string EndpointUrl => $"http://127.0.0.1:{Port}/mcp/";

    public event EventHandler? StatusChanged;
    public event EventHandler<string>? LogAdded;

    public static IReadOnlyList<McpToolDefinition> Tools { get; } =
    [
        new("imagenid_status", "Get Imagenid app version, edition, active tab, MCP status, and canvas info.", """{"type":"object","properties":{}}"""),
        new("tab_list", "List all open document tabs with id, title, dimensions, dirty flag, and active state.", """{"type":"object","properties":{}}"""),
        new("tab_new", "Create a new document tab (blank by default or optional template).", """{"type":"object","properties":{"title":{"type":"string"},"width":{"type":"integer"},"height":{"type":"integer"},"transparent":{"type":"boolean"},"template":{"type":"boolean"}}}"""),
        new("tab_switch", "Switch active tab by tab id or zero-based index.", """{"type":"object","properties":{"tabId":{"type":"string"},"index":{"type":"integer"}}}"""),
        new("tab_rename", "Rename an open tab (defaults to active tab).", """{"type":"object","properties":{"tabId":{"type":"string"},"title":{"type":"string"}},"required":["title"]}"""),
        new("tab_close", "Close a tab by id (defaults to active tab).", """{"type":"object","properties":{"tabId":{"type":"string"}}}"""),
        new("document_get", "Get full JSON structure of the active document (canvas, background, effects, layers).", """{"type":"object","properties":{}}"""),
        new("document_open", "Open a .imagenid project file or image file into a tab.", """{"type":"object","properties":{"path":{"type":"string"},"newTab":{"type":"boolean"}},"required":["path"]}"""),
        new("document_save", "Save the active document as a .imagenid project file.", """{"type":"object","properties":{"path":{"type":"string"}}}"""),
        new("document_resize", "Resize the active document canvas.", """{"type":"object","properties":{"width":{"type":"integer"},"height":{"type":"integer"}},"required":["width","height"]}"""),
        new("document_set_background", "Set canvas background (transparent, solid hex, or linear/radial gradient).", """{"type":"object","properties":{"transparent":{"type":"boolean"},"colorHex":{"type":"string"},"gradientKind":{"type":"string","enum":["LinearGradient","RadialGradient"]},"gradientAngle":{"type":"number"},"stops":{"type":"array","items":{"type":"object","properties":{"offset":{"type":"number"},"colorHex":{"type":"string"}}}}}}"""),
        new("document_set_effects", "Adjust global canvas effects (brightness, contrast, saturation, hue, temperature, exposure, vignette, noise, stripes, preset, rotation).", """{"type":"object","properties":{"rotation":{"type":"number"},"brightness":{"type":"number"},"contrast":{"type":"number"},"saturation":{"type":"number"},"hue":{"type":"number"},"temperature":{"type":"number"},"exposure":{"type":"number"},"vignetteEnabled":{"type":"boolean"},"vignetteIntensity":{"type":"number"},"noiseEnabled":{"type":"boolean"},"noiseOpacity":{"type":"number"},"stripesEnabled":{"type":"boolean"},"stripesOpacity":{"type":"number"},"preset":{"type":"string"}}}"""),
        new("document_export", "Export the active document to PNG, JPEG, or WebP at custom resolution.", """{"type":"object","properties":{"path":{"type":"string"},"format":{"type":"string","enum":["png","jpeg","webp"]},"width":{"type":"integer"},"height":{"type":"integer"},"quality":{"type":"integer"},"transparent":{"type":"boolean"}},"required":["path"]}"""),
        new("document_screenshot", "Render the active canvas to a temporary PNG and return its path (and optional base64).", """{"type":"object","properties":{"maxSize":{"type":"integer"},"includeBase64":{"type":"boolean"}}}"""),
        new("object_list", "List all layers/objects in the active document (bottom to top).", """{"type":"object","properties":{}}"""),
        new("object_get", "Get full JSON properties of one object by id.", """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        new("object_add_text", "Add a styled text or 3D text object to the active canvas.", """{"type":"object","properties":{"text":{"type":"string"},"name":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},"fontSize":{"type":"number"},"fontFamily":{"type":"string"},"colorHex":{"type":"string"},"bold":{"type":"boolean"},"italic":{"type":"boolean"},"underline":{"type":"boolean"},"allCaps":{"type":"boolean"},"letterSpacing":{"type":"number"},"curveAngle":{"type":"number"},"strokeWidth":{"type":"number"},"strokeColorHex":{"type":"string"},"shadowEnabled":{"type":"boolean"},"threeDEnabled":{"type":"boolean"},"threeDDepth":{"type":"number"}},"required":["text"]}"""),
        new("object_add_shape", "Add a vector shape (Rectangle, RoundedRectangle, Circle, Ellipse, Triangle, Diamond, Pentagon, Hexagon, Octagon, Star, Heart, Arrow, DoubleArrow, etc.).", """{"type":"object","properties":{"kind":{"type":"string"},"name":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},"width":{"type":"number"},"height":{"type":"number"},"fillHex":{"type":"string"},"cornerRadius":{"type":"number"},"polygonSides":{"type":"integer"},"strokeWidth":{"type":"number"},"strokeColorHex":{"type":"string"}}}"""),
        new("object_add_sticker", "Add a built-in vector sticker by id or Unicode emoji.", """{"type":"object","properties":{"stickerId":{"type":"string"},"emoji":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},"size":{"type":"number"}}}"""),
        new("object_add_image", "Import a local image file onto the active canvas.", """{"type":"object","properties":{"path":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},"width":{"type":"number"},"height":{"type":"number"},"tabId":{"type":"string"}},"required":["path"]}"""),
        new("object_add_image_url", "Download an image from an HTTP(S) URL and import it into a tab.", """{"type":"object","properties":{"url":{"type":"string"},"name":{"type":"string"},"tabId":{"type":"string"},"newTab":{"type":"boolean"}},"required":["url"]}"""),
        new("object_update", "Update transform, text, color, opacity, visibility, lock, rotation, shadow, stroke, or 3D properties of an object by id.", """{"type":"object","properties":{"id":{"type":"string"},"name":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},"width":{"type":"number"},"height":{"type":"number"},"rotation":{"type":"number"},"opacity":{"type":"number"},"visible":{"type":"boolean"},"locked":{"type":"boolean"},"text":{"type":"string"},"fontSize":{"type":"number"},"fontFamily":{"type":"string"},"colorHex":{"type":"string"},"curveAngle":{"type":"number"},"threeDEnabled":{"type":"boolean"},"threeDDepth":{"type":"number"}},"required":["id"]}"""),
        new("object_delete", "Delete an object by id.", """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        new("object_duplicate", "Duplicate an object by id.", """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}"""),
        new("object_reorder", "Reorder a layer (front, back, forward, backward).", """{"type":"object","properties":{"id":{"type":"string"},"action":{"type":"string","enum":["front","back","forward","backward"]}},"required":["id","action"]}"""),
        new("object_select", "Select one or more objects by id.", """{"type":"object","properties":{"ids":{"type":"array","items":{"type":"string"}}},"required":["ids"]}"""),
        new("object_align", "Align an object relative to canvas (left, right, top, bottom, centerH, centerV).", """{"type":"object","properties":{"id":{"type":"string"},"alignment":{"type":"string","enum":["left","right","top","bottom","centerH","centerV"]}},"required":["id","alignment"]}"""),
        new("image_remove_background", "Apply instant chroma-key background removal to an image object.", """{"type":"object","properties":{"id":{"type":"string"},"enabled":{"type":"boolean"},"targetColorHex":{"type":"string"},"tolerance":{"type":"number"},"smoothEdge":{"type":"number"},"spillSuppression":{"type":"boolean"}},"required":["id"]}"""),
        new("drawing_add_stroke", "Add a smooth vector drawing stroke (Pen, Brush, Neon, Dashed, Eraser) onto the canvas.", """{"type":"object","properties":{"mode":{"type":"string","enum":["Pen","Brush","Neon","Dashed","Eraser"]},"colorHex":{"type":"string"},"width":{"type":"number"},"opacity":{"type":"number"},"points":{"type":"array","items":{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}}}}},"required":["points"]}"""),
        new("history_undo", "Undo the last action on the active tab.", """{"type":"object","properties":{}}"""),
        new("history_redo", "Redo the last undone action on the active tab.", """{"type":"object","properties":{}}"""),
        new("search_images", "Search web images (Google Custom Search API when configured, or Wikimedia Commons fallback).", """{"type":"object","properties":{"query":{"type":"string"},"limit":{"type":"integer"}},"required":["query"]}"""),
        new("object_boolean_op", "Combine 2+ shape objects using Union, Subtract, Intersect, or Xor.", """{"type":"object","properties":{"ids":{"type":"array","items":{"type":"string"}},"op":{"type":"string","enum":["Union","Subtract","Intersect","Xor"]}},"required":["ids","op"]}"""),
        new("object_copy_style", "Copy visual style from one object and apply it to another.", """{"type":"object","properties":{"sourceId":{"type":"string"},"targetId":{"type":"string"}},"required":["sourceId","targetId"]}"""),
        new("document_magic_resize", "Resize canvas and proportionally reflow/scale all layers.", """{"type":"object","properties":{"width":{"type":"integer"},"height":{"type":"integer"}},"required":["width","height"]}"""),
        new("document_find_replace_text", "Find and replace text across all text layers.", """{"type":"object","properties":{"find":{"type":"string"},"replace":{"type":"string"},"matchCase":{"type":"boolean"}},"required":["find","replace"]}"""),
        new("document_batch_export", "Batch export active design to standard social sizes into a folder.", """{"type":"object","properties":{"folder":{"type":"string"},"format":{"type":"string","enum":["png","jpeg","webp"]}},"required":["folder"]}"""),
        new("text_style_save", "Save a text object's visual style as a named custom preset.", """{"type":"object","properties":{"id":{"type":"string"},"name":{"type":"string"}},"required":["id","name"]}""")
    ];

    public ImagenidMcpServer(DispatcherQueue uiQueue, Func<string, JsonElement, Task<object?>> toolHandler)
    {
        _uiQueue = uiQueue;
        _toolHandler = toolHandler;
    }

    public IReadOnlyList<string> GetRecentLogs() => _recentLogs.ToArray();

    public void Start(int port)
    {
        Stop();
        Port = Math.Clamp(port, 1024, 65535);
        _cts = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add(EndpointUrl);
        _listener.Start();
        Log($"Started MCP server on {EndpointUrl}");
        StatusChanged?.Invoke(this, EventArgs.Empty);
        _ = Task.Run(() => ListenLoopAsync(_listener, _cts.Token));
    }

    public void Stop()
    {
        if (_cts != null)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
        }
        if (_listener != null)
        {
            try { _listener.Stop(); _listener.Close(); } catch { }
            _listener = null;
            Log("Stopped MCP server");
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string BuildClientConfigJson()
    {
        var serverObj = new JsonObject
        {
            ["url"] = EndpointUrl
        };
        if (RequireAuth && !string.IsNullOrWhiteSpace(AuthToken))
        {
            serverObj["headers"] = new JsonObject
            {
                ["Authorization"] = $"Bearer {AuthToken}"
            };
        }
        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["imagenid"] = serverObj
            }
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private async Task ListenLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync();
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleRequestAsync(ctx), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        resp.AddHeader("Access-Control-Allow-Origin", "*");
        resp.AddHeader("Access-Control-Allow-Headers", "Content-Type, Authorization");
        resp.AddHeader("Access-Control-Allow-Methods", "POST, GET, OPTIONS");

        try
        {
            if (req.HttpMethod == "OPTIONS")
            {
                resp.StatusCode = 204;
                resp.Close();
                return;
            }

            if (RequireAuth && !string.IsNullOrWhiteSpace(AuthToken))
            {
                var auth = req.Headers["Authorization"] ?? "";
                if (!string.Equals(auth, $"Bearer {AuthToken}", StringComparison.Ordinal))
                {
                    await WriteJsonAsync(resp, 401, """{"error":"Unauthorized: invalid or missing Bearer token"}""");
                    return;
                }
            }

            if (req.HttpMethod == "GET")
            {
                await WriteJsonAsync(resp, 200, JsonSerializer.Serialize(new
                {
                    name = "imagenid-mcp",
                    version = UpdateService.CurrentVersion,
                    endpoint = EndpointUrl,
                    tools = Tools.Count,
                    status = "ready"
                }));
                return;
            }

            using var sr = new StreamReader(req.InputStream, Encoding.UTF8);
            var body = await sr.ReadToEndAsync();
            if (string.IsNullOrWhiteSpace(body))
            {
                await WriteJsonAsync(resp, 400, """{"jsonrpc":"2.0","error":{"code":-32700,"message":"Empty request"}}""");
                return;
            }

            using var jsonDoc = JsonDocument.Parse(body);
            var root = jsonDoc.RootElement;
            var method = root.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
            JsonElement? idElem = root.TryGetProperty("id", out var idProp) ? idProp.Clone() : null;

            if (idElem == null)
            {
                // Notification (e.g. notifications/initialized)
                resp.StatusCode = 202;
                resp.Close();
                return;
            }

            object? resultObj = null;
            object? errorObj = null;

            switch (method)
            {
                case "initialize":
                    Log("Client connected (initialize)");
                    resultObj = new
                    {
                        protocolVersion = "2024-11-05",
                        capabilities = new { tools = new { } },
                        serverInfo = new { name = "imagenid-mcp", version = UpdateService.CurrentVersion }
                    };
                    break;

                case "ping":
                    resultObj = new { };
                    break;

                case "tools/list":
                    resultObj = new
                    {
                        tools = Tools.Select(t => new
                        {
                            name = t.Name,
                            description = t.Description,
                            inputSchema = JsonSerializer.Deserialize<JsonElement>(t.InputSchemaJson)
                        }).ToArray()
                    };
                    break;

                case "tools/call":
                {
                    var p = root.GetProperty("params");
                    var toolName = p.GetProperty("name").GetString() ?? "";
                    var args = p.TryGetProperty("arguments", out var ap)
                        ? ap.Clone()
                        : JsonSerializer.Deserialize<JsonElement>("{}");

                    TotalCalls++;
                    Log($"tools/call → {toolName}");
                    try
                    {
                        var payload = await DispatchOnUiAsync(toolName, args);
                        var text = payload is string s ? s : JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = false });
                        resultObj = new
                        {
                            content = new[] { new { type = "text", text } }
                        };
                    }
                    catch (Exception ex)
                    {
                        Log($"ERROR {toolName}: {ex.Message}");
                        resultObj = new
                        {
                            isError = true,
                            content = new[] { new { type = "text", text = ex.Message } }
                        };
                    }
                    break;
                }

                default:
                    errorObj = new { code = -32601, message = $"Method not found: {method}" };
                    break;
            }

            var response = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = JsonNode.Parse(idElem.Value.GetRawText())
            };
            if (errorObj != null)
                response["error"] = JsonSerializer.SerializeToNode(errorObj);
            else
                response["result"] = JsonSerializer.SerializeToNode(resultObj);

            await WriteJsonAsync(resp, 200, response.ToJsonString());
        }
        catch (Exception ex)
        {
            Log($"HTTP Error: {ex.Message}");
            try { await WriteJsonAsync(resp, 500, JsonSerializer.Serialize(new { error = ex.Message })); } catch { }
        }
    }

    private Task<object?> DispatchOnUiAsync(string toolName, JsonElement args)
    {
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enqueued = _uiQueue.TryEnqueue(async () =>
        {
            try
            {
                var res = await _toolHandler(toolName, args);
                tcs.SetResult(res);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        if (!enqueued) tcs.SetException(new InvalidOperationException("Failed to dispatch onto Imagenid UI thread."));
        return tcs.Task;
    }

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _recentLogs.Enqueue(line);
        while (_recentLogs.Count > 50) _recentLogs.TryDequeue(out _);
        LogAdded?.Invoke(this, line);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, string json)
    {
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(json);
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.Close();
    }

    public void Dispose() => Stop();
}
