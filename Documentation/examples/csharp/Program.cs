using System.Net.WebSockets;
using System.Security;
using System.Text;
using System.Text.Json;

var streamUrl = Environment.GetEnvironmentVariable("STREAM_URL") ?? "ws://127.0.0.1:8080/audio";

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:8080");

var app = builder.Build();
app.UseWebSockets();

app.MapPost("/calls", (JsonElement call) =>
{
    var status = call.GetProperty("CallStatus").GetString();
    Console.WriteLine($"Call {call.GetProperty("CallId").GetString()}: {status}");

    if (status != "incoming") return Results.Ok();

    var url = SecurityElement.Escape(streamUrl);
    return Results.Content(
        $"<Response><Connect><Stream url=\"{url}\" /></Connect></Response>",
        "application/xml");
});

app.Map("/audio", async (HttpContext context) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var sampleRate = context.Request.Headers["X-Audio-Sample-Rate"].ToString();
    Console.WriteLine($"Audio connected at {sampleRate} Hz");

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var buffer = new byte[8192];

    try
    {
        while (socket.State == WebSocketState.Open)
        {
            var message = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), context.RequestAborted);
            if (message.MessageType == WebSocketMessageType.Close) break;

            var data = new ArraySegment<byte>(buffer, 0, message.Count);
            if (message.MessageType == WebSocketMessageType.Binary)
            {
                await socket.SendAsync(data, WebSocketMessageType.Binary, message.EndOfMessage, context.RequestAborted);
                continue;
            }

            var text = Encoding.UTF8.GetString(data);
            Console.WriteLine($"Received {text}");
            if (text == "DTMF:#") break;
        }

        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
        }
    }
    catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
    {
        Console.WriteLine($"Audio connection lost: {ex.Message}");
    }

    Console.WriteLine("Audio closed");
});

app.Run();
