using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// The connected TVs (or test browsers). Each has its own small queue; if one falls behind, its oldest
/// messages are dropped rather than letting the audio pile up and drift further behind. Messages from the TV
/// (remote-control commands) are passed to <see cref="CommandReceived"/>.
/// </summary>
public sealed class ClientHub
{
    private readonly ConcurrentDictionary<int, Channel<Outgoing>> _clients = new();
    private int _nextId;

    private readonly record struct Outgoing(byte[] Data, bool Text);

    public int Count => _clients.Count;

    /// <summary>A command from a TV, e.g. "playpause", "next", "prev".</summary>
    public event Action<string>? CommandReceived;

    /// <summary>Queues an audio chunk for every client; returns how many there are.</summary>
    public int Broadcast(byte[] message)
    {
        foreach (var queue in _clients.Values) queue.Writer.TryWrite(new Outgoing(message, false));
        return _clients.Count;
    }

    /// <summary>Queues a JSON text message for every client.</summary>
    public void BroadcastText(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        foreach (var queue in _clients.Values) queue.Writer.TryWrite(new Outgoing(bytes, true));
    }

    /// <param name="greeting">Text messages sent first: the hello, and what's playing now.</param>
    public async Task ServeAsync(WebSocket ws, IEnumerable<string> greeting, IPAddress? from, CancellationToken token)
    {
        int id = Interlocked.Increment(ref _nextId);
        // About 2.5 s of audio at 40 ms a chunk.
        var queue = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        Console.WriteLine($"\n  TV connected: {from}");
        try
        {
            foreach (var text in greeting)
                await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);
            _clients[id] = queue;

            // Read commands from the TV, and notice when it closes.
            var receive = Task.Run(async () =>
            {
                var buf = new byte[4096];
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buf, token);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    if (r.MessageType == WebSocketMessageType.Text && r.EndOfMessage) OnText(Encoding.UTF8.GetString(buf, 0, r.Count));
                }
            }, token);

            while (ws.State == WebSocketState.Open && !receive.IsCompleted)
            {
                var read = queue.Reader.ReadAsync(token).AsTask();
                if (await Task.WhenAny(read, receive) != read) break;
                var msg = await read;
                await ws.SendAsync(msg.Data, msg.Text ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, token);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        finally
        {
            _clients.TryRemove(id, out _);
            Console.WriteLine($"\n  TV disconnected: {from}");
        }
    }

    private void OnText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("type", out var t) && t.GetString() == "control" &&
                root.TryGetProperty("action", out var a) && a.GetString() is { } action)
                CommandReceived?.Invoke(action);
        }
        catch (JsonException) { }
    }
}
