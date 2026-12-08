using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// The connected TVs (or test browsers). Each has its own small queue; if one falls behind, its oldest
/// messages are dropped rather than letting the audio pile up and drift further behind.
/// </summary>
public sealed class ClientHub
{
    private readonly ConcurrentDictionary<int, Channel<byte[]>> _clients = new();
    private int _nextId;

    public int Count => _clients.Count;

    /// <summary>Queues a message for every client; returns how many there are.</summary>
    public int Broadcast(byte[] message)
    {
        foreach (var queue in _clients.Values) queue.Writer.TryWrite(message);
        return _clients.Count;
    }

    public async Task ServeAsync(WebSocket ws, string helloJson, IPAddress? from, CancellationToken token)
    {
        int id = Interlocked.Increment(ref _nextId);
        // About 2.5 s of audio at 40 ms a chunk.
        var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        Console.WriteLine($"\n  TV connected: {from}");
        try
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(helloJson), WebSocketMessageType.Text, true, token);
            _clients[id] = queue;

            // Watch for the client closing while we send.
            var receive = Task.Run(async () =>
            {
                var buf = new byte[1024];
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buf, token);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                }
            }, token);

            while (ws.State == WebSocketState.Open && !receive.IsCompleted)
            {
                var read = queue.Reader.ReadAsync(token).AsTask();
                if (await Task.WhenAny(read, receive) != read) break;
                await ws.SendAsync(await read, WebSocketMessageType.Binary, true, token);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        finally
        {
            _clients.TryRemove(id, out _);
            Console.WriteLine($"\n  TV disconnected: {from}");
        }
    }
}
