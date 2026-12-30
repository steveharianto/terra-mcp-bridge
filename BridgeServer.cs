#nullable enable
using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Terraria;

namespace TerraMcpBridge;

public sealed record ApiResult(int StatusCode, object Body);

public sealed class BridgeServer : IDisposable
{
    public const string ModVersion = "0.4.0";
    private const int StartPort = 7778;
    private const int EndPort = 7788;
    private const int MaxBodyBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private byte[] _tokenBytes = Array.Empty<byte>();
    private string _tokenHex = string.Empty;
    private readonly Action<string> _logInfo;
    private readonly Action<string> _logWarn;

    public string? Url { get; private set; }

    public BridgeServer(Action<string> logInfo, Action<string> logWarn)
    {
        _logInfo = logInfo;
        _logWarn = logWarn;
    }

    public static string ConfigPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "terra-mcp",
            "bridge.json");

    public void Start()
    {
        Stop();

        _tokenBytes = Encoding.UTF8.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant());
        _tokenHex = Encoding.UTF8.GetString(_tokenBytes);

        for (int port = StartPort; port <= EndPort; port++)
        {
            var candidate = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(candidate);
            try
            {
                listener.Start();
                _listener = listener;
                Url = $"http://127.0.0.1:{port}";
                break;
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }

        if (_listener == null || Url == null)
        {
            _logWarn($"Could not bind HTTP listener on 127.0.0.1:{StartPort}-{EndPort}.");
            return;
        }

        WriteConfigFile();

        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
        _logInfo($"Live bridge listening on {Url}");
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }

        var listener = _listener;
        _listener = null;
        if (listener != null)
        {
            try { listener.Stop(); } catch { }
            try { listener.Close(); } catch { }
        }

        if (_acceptTask != null)
        {
            try { _acceptTask.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
            _acceptTask = null;
        }

        cts?.Dispose();
        Url = null;
        DeleteConfigFileIfOwned();
    }

    public void Dispose() => Stop();

    private void WriteConfigFile()
    {
        try
        {
            var dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var payload = new
            {
                url = Url,
                token = _tokenHex,
                pid = Environment.ProcessId,
                worldName = Main.worldName ?? string.Empty,
                modVersion = ModVersion,
            };

            var json = JsonSerializer.Serialize(payload, JsonOpts);
            File.WriteAllText(ConfigPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            _logWarn($"Failed to write bridge.json: {ex.Message}");
        }
    }

    private void DeleteConfigFileIfOwned()
    {
        try
        {
            if (!File.Exists(ConfigPath))
                return;

            var text = File.ReadAllText(ConfigPath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("pid", out var pidProp) &&
                pidProp.TryGetInt32(out int pid) &&
                pid == Environment.ProcessId)
            {
                File.Delete(ConfigPath);
            }
        }
        catch
        {
            // Ignore cleanup errors on shutdown.
        }
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    _logWarn($"Accept loop error: {ex.Message}");
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            if (!ValidateToken(ctx.Request.Headers["X-Terra-Token"]))
            {
                await WriteJsonAsync(ctx.Response, 401, new { error = "Unauthorized" }).ConfigureAwait(false);
                return;
            }

            string method = ctx.Request.HttpMethod.ToUpperInvariant();
            string path = ctx.Request.Url?.AbsolutePath.TrimEnd('/') ?? string.Empty;
            if (string.IsNullOrEmpty(path))
                path = "/";

            JsonDocument? bodyDoc = null;
            JsonElement? bodyElem = null;
            if (ctx.Request.HasEntityBody && (method == "POST" || method == "PUT"))
            {
                try
                {
                    bodyDoc = await ReadBodyJsonAsync(ctx.Request).ConfigureAwait(false);
                    if (bodyDoc != null)
                        bodyElem = bodyDoc.RootElement.Clone();
                }
                catch (InvalidOperationException ex)
                {
                    await WriteJsonAsync(ctx.Response, 413, new { error = ex.Message }).ConfigureAwait(false);
                    return;
                }
                catch (JsonException ex)
                {
                    await WriteJsonAsync(ctx.Response, 400, new { error = $"Invalid JSON: {ex.Message}" }).ConfigureAwait(false);
                    return;
                }
                finally
                {
                    bodyDoc?.Dispose();
                }
            }

            bool includeBanks = true;
            var includeBanksParam = ctx.Request.QueryString["includeBanks"];
            if (!string.IsNullOrEmpty(includeBanksParam) && bool.TryParse(includeBanksParam, out bool parsed))
                includeBanks = parsed;

            int visionW = ParseQueryInt(ctx.Request.QueryString["visionW"], 45);
            int visionH = ParseQueryInt(ctx.Request.QueryString["visionH"], 27);
            int radius = ParseQueryInt(ctx.Request.QueryString["radius"], 50);

            int? mapX = ParseQueryOptInt(ctx.Request.QueryString["x"]);
            int? mapY = ParseQueryOptInt(ctx.Request.QueryString["y"]);
            int? mapW = ParseQueryOptInt(ctx.Request.QueryString["width"]);
            int? mapH = ParseQueryOptInt(ctx.Request.QueryString["height"]);
            int mapCols = ParseQueryInt(ctx.Request.QueryString["cols"], 100);
            int mapRows = ParseQueryInt(ctx.Request.QueryString["rows"], 32);
            bool exploredOnly = bool.TryParse(ctx.Request.QueryString["exploredOnly"], out bool expParsed) && expParsed;
            string? recipeQuery = ctx.Request.QueryString["query"];
            bool craftableOnly = bool.TryParse(ctx.Request.QueryString["craftableOnly"], out bool coParsed) && coParsed;
            int recipeLimit = ParseQueryInt(ctx.Request.QueryString["limit"], 60);

            int waitMs = 0;
            bool observeAfter = false;
            if (bodyElem.HasValue && bodyElem.Value.ValueKind == JsonValueKind.Object)
            {
                if (bodyElem.Value.TryGetProperty("waitMs", out var wm) && wm.TryGetInt32(out int wmi))
                    waitMs = Math.Clamp(wmi, 0, 10000);
                if (bodyElem.Value.TryGetProperty("observeAfter", out var oa) && (oa.ValueKind == JsonValueKind.True || oa.ValueKind == JsonValueKind.False))
                    observeAfter = oa.GetBoolean();
                else if (waitMs > 0)
                    observeAfter = true;
            }

            ApiResult result;
            try
            {
                result = await BridgeSystem.RunOnMainThreadAsync(() =>
                {
                    return (method, path) switch
                    {
                        ("GET", "/ping") => Handlers.HandlePing(),
                        ("GET", "/player/state") => Handlers.HandlePlayerState(),
                        ("GET", "/player/inventory") => Handlers.HandlePlayerInventory(includeBanks),
                        ("GET", "/ai/observe") => AiPerception.HandleObserve(visionW, visionH, radius),
                        ("GET", "/ai/map") => AiPerception.HandleWorldMap(mapX, mapY, mapW, mapH, mapCols, mapRows, exploredOnly),
                        ("GET", "/ai/skills") => AiPerception.HandleListSkills(),
                        ("GET", "/ai/recipes") => CraftingActions.HandleListRecipes(recipeQuery, craftableOnly, recipeLimit),
                        ("POST", "/world/inspect") => Handlers.HandleWorldInspect(bodyElem),
                        ("POST", "/world/undo") => Handlers.HandleWorldUndo(),
                        ("POST", "/world/clear") => WorldBuilders.HandleClearRect(bodyElem),
                        ("POST", "/world/place-tile") => WorldBuilders.HandlePlaceTile(bodyElem),
                        ("POST", "/world/build-arena") => WorldBuilders.HandleBuildArena(bodyElem),
                        ("POST", "/world/build-skybridge") => WorldBuilders.HandleBuildSkybridge(bodyElem),
                        ("POST", "/world/dig-hellevator") => WorldBuilders.HandleDigHellevator(bodyElem),
                        ("POST", "/world/build-npc-houses") => WorldBuilders.HandleBuildNpcHouses(bodyElem),
                        ("POST", "/player/give") => PlayerAndWorldActions.HandleGiveItem(bodyElem),
                        ("POST", "/player/remove") => PlayerAndWorldActions.HandleRemoveItem(bodyElem),
                        ("POST", "/player/teleport") => PlayerAndWorldActions.HandleTeleport(bodyElem),
                        ("POST", "/player/inventory/manage") => InventoryManager.HandleManageInventory(bodyElem),
                        ("POST", "/world/control") => PlayerAndWorldActions.HandleWorldControl(bodyElem),
                        ("POST", "/ai/act") => AiGameplay.HandleAct(bodyElem),
                        ("POST", "/ai/sequence") => AiGameplay.HandleSequence(bodyElem),
                        ("POST", "/ai/navigate") => AiGameplay.HandleNavigate(bodyElem),
                        ("POST", "/ai/craft") => CraftingActions.HandleCraft(bodyElem),
                        _ => new ApiResult(404, new { error = $"Not found: {method} {path}" }),
                    };
                }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

                // Non-blocking background wait + re-observation for /ai/act, /ai/sequence, and /ai/navigate
                if (result.StatusCode == 200 && (path == "/ai/act" || path == "/ai/sequence" || path == "/ai/navigate") && (waitMs > 0 || observeAfter))
                {
                    if (waitMs > 0)
                        await Task.Delay(waitMs).ConfigureAwait(false);

                    object? obs = await BridgeSystem.RunOnMainThreadAsync(
                        () => AiPerception.BuildObservationData(45, 27, 50),
                        TimeSpan.FromSeconds(5)).ConfigureAwait(false);

                    result = new ApiResult(200, new { action = result.Body, observation = obs });
                }
            }
            catch (TimeoutException)
            {
                result = new ApiResult(504, new { error = "Timed out waiting for Terraria main thread." });
            }
            catch (Exception ex)
            {
                result = new ApiResult(500, new { error = ex.Message });
            }

            await WriteJsonAsync(ctx.Response, result.StatusCode, result.Body).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                ctx.Response.StatusCode = 500;
                ctx.Response.Close();
            }
            catch { }
        }
    }

    private bool ValidateToken(string? headerValue)
    {
        if (string.IsNullOrEmpty(headerValue) || _tokenBytes.Length == 0)
            return false;

        var provided = Encoding.UTF8.GetBytes(headerValue);
        if (provided.Length != _tokenBytes.Length)
            return false;

        return CryptographicOperations.FixedTimeEquals(provided, _tokenBytes);
    }

    private static async Task<JsonDocument?> ReadBodyJsonAsync(HttpListenerRequest req)
    {
        if (req.ContentLength64 > MaxBodyBytes)
            throw new InvalidOperationException($"Request body exceeds {MaxBodyBytes} bytes.");

        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int total = 0;
        int read;
        while ((read = await req.InputStream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxBodyBytes)
                throw new InvalidOperationException($"Request body exceeds {MaxBodyBytes} bytes.");
            ms.Write(buffer, 0, read);
        }

        if (total == 0)
            return null;

        ms.Position = 0;
        return JsonDocument.Parse(ms);
    }

    private static int ParseQueryInt(string? val, int fallback) =>
        !string.IsNullOrEmpty(val) && int.TryParse(val, out int parsed) ? parsed : fallback;

    private static int? ParseQueryOptInt(string? val) =>
        !string.IsNullOrEmpty(val) && int.TryParse(val, out int parsed) ? parsed : null;

    private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, object body)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, JsonOpts);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        response.OutputStream.Close();
    }
}
