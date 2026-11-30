using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace BoltWebControl.Audio;

public record AudioSettingsRequest(string? InputId, string? OutputId, int? FrameMs);

/// <summary>
/// REST + websocket voor audio. Alles op dezelfde poort als de rest van de app, dus het
/// loopt gewoon mee door BoltTunnel (HTTPS → wss://).
/// </summary>
public static class AudioEndpoints
{
    private const int MaxMessage = 8192;

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/audio/devices", (AudioDeviceService svc) => Results.Ok(svc.GetDevices()));

        app.MapGet("/api/audio/settings", (AudioSettings s) => Results.Ok(new { s.InputId, s.OutputId, s.FrameMs }));

        app.MapPost("/api/audio/settings", (AudioSettingsRequest req, AudioSettings s, AudioEngine engine) =>
        {
            s.Update(req.InputId, req.OutputId, req.FrameMs);
            var error = engine.Restart();
            return error is null
                ? Results.Ok(new { ok = true })
                : Results.Json(new { ok = false, msg = error }, statusCode: 500);
        });

        app.MapGet("/ws/audio", async (HttpContext ctx, AudioEngine engine, ILoggerFactory loggers) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
                return Results.BadRequest("WebSocket verwacht");

            var log = loggers.CreateLogger("BoltWebControl.Audio");
            var codec = string.Equals(ctx.Request.Query["codec"], "opus", StringComparison.OrdinalIgnoreCase)
                ? AudioCodec.Opus : AudioCodec.Ulaw;
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();

            AudioClient client;
            try
            {
                client = engine.Join(codec);
            }
            catch (Exception ex)
            {
                log.LogWarning("Audio starten mislukt: {m}", ex.Message);
                try
                {
                    await SendTextAsync(ws, JsonSerializer.Serialize(new { type = "error", msg = ex.Message }), ctx.RequestAborted);
                    await ws.CloseAsync(WebSocketCloseStatus.InternalServerError, "audio", CancellationToken.None);
                }
                catch (Exception) { /* browser is al weg */ }
                return Results.Empty;
            }

            log.LogInformation("Audio: browser {id} luistert mee, {c} ({n} totaal)", client.Id, codec, engine.ClientCount);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            try
            {
                var hello = JsonSerializer.Serialize(new
                {
                    type = "hello",
                    codec = codec == AudioCodec.Opus ? "opus" : "ulaw",
                    rate = MiniAudioDevice.SampleRate,
                    frameMs = engine.FrameMs,
                });
                await SendTextAsync(ws, hello, cts.Token);
                var sender = SendLoopAsync(ws, client, cts.Token);
                await ReceiveLoopAsync(ws, engine, client, cts.Token);
                cts.Cancel();
                await sender;
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            finally
            {
                engine.Leave(client);
                log.LogInformation("Audio: browser {id} weg ({n} over)", client.Id, engine.ClientCount);
            }
            return Results.Empty;
        });
    }

    private static Task SendTextAsync(WebSocket ws, string text, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(text).AsMemory(), WebSocketMessageType.Text, true, ct).AsTask();

    private static async Task SendLoopAsync(WebSocket ws, AudioClient client, CancellationToken ct)
    {
        try
        {
            await foreach (var frame in client.Outgoing.Reader.ReadAllAsync(ct))
            {
                if (ws.State != WebSocketState.Open) break;
                await ws.SendAsync(frame.AsMemory(), WebSocketMessageType.Binary, true, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
    }

    private static async Task ReceiveLoopAsync(WebSocket ws, AudioEngine engine, AudioClient client, CancellationToken ct)
    {
        var buf = new byte[MaxMessage];
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            int len = 0;
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(new ArraySegment<byte>(buf, len, buf.Length - len), ct);
                if (r.MessageType == WebSocketMessageType.Close) return;
                len += r.Count;
                if (len >= buf.Length && !r.EndOfMessage) return;   // onzin of te groot: verbinding sluiten
            } while (!r.EndOfMessage);

            if (r.MessageType == WebSocketMessageType.Binary)
            {
                if (len > 1 && (buf[0] == AudioEngine.FrameUlaw || buf[0] == AudioEngine.FrameOpus))
                    engine.OnTx(client, buf[0], new ReadOnlySpan<byte>(buf, 1, len - 1));
            }
            else if (Encoding.UTF8.GetString(buf, 0, len) == "txstop")
            {
                engine.TxStop(client);
            }
        }
    }
}
