using System.Collections.Concurrent;
using System.Threading.Channels;
using Autofix.Application;

namespace Autofix.Server;

public sealed record SseEvent(string Id, string Type, string Data, DateTimeOffset At);

public sealed class EventStreamService
{
    private readonly ConcurrentDictionary<Guid, Channel<SseEvent>> _subscribers = new();

    public int SubscriberCount => _subscribers.Count;

    public (Guid Id, ChannelReader<SseEvent> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<SseEvent>(new BoundedChannelOptions(256)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _subscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (_subscribers.TryRemove(id, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    public void Publish(SseEvent evt)
    {
        foreach (var channel in _subscribers.Values)
        {
            channel.Writer.TryWrite(evt);
        }
    }
}

public sealed class ServerEventPublisher : IEventPublisher
{
    private readonly EventStreamService _stream;

    public ServerEventPublisher(EventStreamService stream)
    {
        _stream = stream;
    }

    public void Publish(string type, object payload)
    {
        _stream.Publish(new SseEvent(
            Guid.NewGuid().ToString("N"),
            type,
            JsonUtil.Serialize(payload),
            DateTimeOffset.UtcNow));
    }
}
