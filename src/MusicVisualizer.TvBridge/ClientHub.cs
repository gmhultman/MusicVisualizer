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
    private readonly ConcurrentDictionary<int, Client> _clients = new();
    private readonly int _capacity;
    private readonly bool _dropOldest;
    private readonly string _what;
    private int _nextId;

    /// <param name="capacity">Messages queued per client.</param>
    /// <param name="dropOldest">
    /// True for audio: a client that falls behind loses its oldest chunks. False for video, where a missing
    /// fragment breaks the stream: a client that falls that far behind is disconnected instead (it reconnects
    /// and starts fresh).
    /// </param>
    public ClientHub(int capacity = 64, bool dropOldest = true, string what = "TV")
    {
        _capacity = capacity;
        _dropOldest = dropOldest;
        _what = what;
    }

    private readonly record struct Outgoing(byte[] Data, bool Text);

    /// <param name="WantsBinary">False for a page that only needs control and song info (no audio chunks).</param>
    private sealed record Client(Channel<Outgoing> Queue, bool WantsBinary);

    public int Count => _clients.Count;

    /// <summary>A command from a TV, e.g. "playpause", "next", "prev".</summary>
    public event Action<string>? CommandReceived;

    /// <summary>Queues an audio chunk for every client; returns how many there are.</summary>
    public int Broadcast(byte[] message)
    {
        int n = 0;
        foreach (var c in _clients.Values)
        {
            if (!c.WantsBinary) continue;
            n++;
            if (!c.Queue.Writer.TryWrite(new Outgoing(message, false)) && !_dropOldest)
                c.Queue.Writer.TryComplete(); // too far behind: disconnect it
        }
        return n;
    }

    /// <summary>Queues a JSON text message for every client.</summary>
    public void BroadcastText(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        foreach (var c in _clients.Values) c.Queue.Writer.TryWrite(new Outgoing(bytes, true));
    }

    /// <param name="greeting">Text messages sent first: the hello, and (audio) what's playing now.</param>
    /// <param name="greetingBinary">A binary message sent after the greeting (video: the stream's init segment).</param>
    /// <param name="wantsBinary">False: send this client text messages only (the video page's control link).</param>
    public async Task ServeAsync(WebSocket ws, IEnumerable<string> greeting, IPAddress? from, CancellationToken token,
                                 byte[]? greetingBinary = null, bool wantsBinary = true)
    {
        int id = Interlocked.Increment(ref _nextId);
        var queue = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(_capacity)
        {
            FullMode = _dropOldest ? BoundedChannelFullMode.DropOldest : BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
        Console.WriteLine($"\n  {_what} connected: {from}");
        try
        {
            // Join first, then greet: anything broadcast meanwhile waits in the queue and goes out after the
            // greeting, so a newer state or the next video fragment is never missed.
            _clients[id] = new Client(queue, wantsBinary);
            foreach (var text in greeting)
                await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);
            if (greetingBinary != null)
                await ws.SendAsync(greetingBinary, WebSocketMessageType.Binary, true, token);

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
        // ChannelClosedException: the queue was closed because this client fell too far behind.
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ChannelClosedException) { }
        finally
        {
            _clients.TryRemove(id, out _);
            Console.WriteLine($"\n  {_what} disconnected: {from}");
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
