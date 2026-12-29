using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MusicVisualizer.TvStream;

/// <summary>
/// The TVs (or phones) connected on one WebSocket endpoint: the video stream, or the control link that carries
/// remote-control commands (passed to <see cref="CommandReceived"/>) and the menu state and song info.
/// Each client has its own queue, so one slow TV doesn't hold up the others.
/// </summary>
public sealed class ClientHub
{
    private readonly ConcurrentDictionary<int, Client> _clients = new();
    private readonly int _capacity;
    private readonly bool _dropOldest;
    private int _nextId;

    /// <param name="capacity">Messages queued per client.</param>
    /// <param name="dropOldest">
    /// True (control link): a client that falls behind loses its oldest messages. False (video), where a missing
    /// fragment breaks the stream: a client that falls that far behind is disconnected instead (it reconnects
    /// and starts fresh).
    /// </param>
    public ClientHub(int capacity = 64, bool dropOldest = true)
    {
        _capacity = capacity;
        _dropOldest = dropOldest;
    }

    /// <summary>A client connected or disconnected (the count changed). Raised on a background thread.</summary>
    public event Action? ClientsChanged;

    private readonly record struct Outgoing(byte[] Data, bool Text);

    private sealed record Client(Channel<Outgoing> Queue);

    public int Count => _clients.Count;

    /// <summary>A command from a TV, e.g. "playpause", "next", "prev".</summary>
    public event Action<string>? CommandReceived;

    /// <summary>Queues an audio chunk for every client; returns how many there are.</summary>
    public int Broadcast(byte[] message)
    {
        foreach (var queue in _clients.Values.Select(c => c.Queue.Writer))
        {
            bool queued = queue.TryWrite(new Outgoing(message, false));
            if (!queued && !_dropOldest) queue.TryComplete(); // too far behind: disconnect it
        }
        return _clients.Count;
    }

    /// <summary>Disconnects every client (their pages reconnect and start over), e.g. when the video restarts.</summary>
    public void DisconnectAll()
    {
        foreach (var c in _clients.Values) c.Queue.Writer.TryComplete();
    }

    /// <summary>Queues a JSON text message for every client.</summary>
    public void BroadcastText(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        foreach (var c in _clients.Values) c.Queue.Writer.TryWrite(new Outgoing(bytes, true));
    }

    /// <param name="greeting">Text messages sent first: the hello, and (audio) what's playing now.</param>
    /// <param name="greetingBinary">A binary message sent after the greeting (video: the stream's init segment).</param>
    public async Task ServeAsync(WebSocket ws, IEnumerable<string> greeting, CancellationToken token, byte[]? greetingBinary = null)
    {
        int id = Interlocked.Increment(ref _nextId);
        var queue = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(_capacity)
        {
            FullMode = _dropOldest ? BoundedChannelFullMode.DropOldest : BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
        try
        {
            // Join first, then greet: anything broadcast meanwhile waits in the queue and goes out after the
            // greeting, so a newer state or the next video fragment is never missed.
            _clients[id] = new Client(queue);
            ClientsChanged?.Invoke();
            foreach (var text in greeting)
                await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token);
            if (greetingBinary != null)
                await ws.SendAsync(greetingBinary, WebSocketMessageType.Binary, true, token);

            // Read commands from the TV, and notice when it closes.
            var receive = Task.Run(() => ReadCommandsAsync(ws, token), token);

            while (ws.State == WebSocketState.Open && !receive.IsCompleted)
            {
                var read = queue.Reader.ReadAsync(token).AsTask();
                if (await Task.WhenAny(read, receive) != read) break;
                var msg = await read;
                await ws.SendAsync(msg.Data, msg.Text ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, token);
            }
        }
        // ChannelClosedException: the queue was closed because this client fell too far behind.
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ChannelClosedException) { /* the TV left: clean up below */ }
        finally
        {
            _clients.TryRemove(id, out _);
            ClientsChanged?.Invoke();
        }
    }

    /// <summary>Passes on the TV's commands until it closes the connection.</summary>
    private async Task ReadCommandsAsync(WebSocket ws, CancellationToken token)
    {
        var buf = new byte[4096];
        while (ws.State == WebSocketState.Open)
        {
            var r = await ws.ReceiveAsync(buf, token);
            if (r.MessageType == WebSocketMessageType.Close) break;
            if (r.MessageType == WebSocketMessageType.Text && r.EndOfMessage) OnText(Encoding.UTF8.GetString(buf, 0, r.Count));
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
        catch (JsonException) { /* not one of our messages: ignore it */ }
    }
}
