using System.Collections.Concurrent;
using System.Threading.Channels;
using Fermata.Core.Models;

namespace Fermata.Web.Pipeline;

internal sealed class SseHub
{
    private readonly ConcurrentDictionary<SessionRef, Feed> feeds = new();

    public bool Begin(SessionRef session) => feeds.TryAdd(session, new Feed());
    public bool IsActive(SessionRef session) => feeds.ContainsKey(session);
    public Subscription? Subscribe(SessionRef session) =>
        feeds.TryGetValue(session, out var feed) ? feed.Subscribe() : null;

    public void Publish(SessionRef session, PipelineEvent item)
    {
        if (feeds.TryGetValue(session, out var feed))
            feed.Publish(item);
    }

    public void Complete(SessionRef session)
    {
        if (feeds.TryRemove(session, out var feed))
            feed.Complete();
    }

    internal sealed class Feed
    {
        private readonly object sync = new();
        private readonly List<PipelineEvent> replay = [];
        private readonly HashSet<ChannelWriter<PipelineEvent>> clients = [];
        private bool closed;

        public Subscription Subscribe()
        {
            var channel = Channel.CreateUnbounded<PipelineEvent>(new UnboundedChannelOptions { SingleReader = true });
            lock (sync)
            {
                foreach (var item in replay)
                    channel.Writer.TryWrite(item);
                if (closed)
                    channel.Writer.TryComplete();
                else
                    clients.Add(channel.Writer);
            }
            return new(this, channel);
        }

        public void Publish(PipelineEvent item)
        {
            lock (sync)
            {
                replay.Add(item);
                foreach (var client in clients)
                    client.TryWrite(item);
            }
        }

        public void Complete()
        {
            lock (sync)
            {
                closed = true;
                foreach (var client in clients)
                    client.TryComplete();
                clients.Clear();
            }
        }

        public void Forget(ChannelWriter<PipelineEvent> client)
        {
            lock (sync)
                clients.Remove(client);
        }
    }

    internal sealed class Subscription(Feed feed, Channel<PipelineEvent> channel) : IDisposable
    {
        public IAsyncEnumerable<PipelineEvent> ReadAllAsync(CancellationToken ct) => channel.Reader.ReadAllAsync(ct);
        public void Dispose() => feed.Forget(channel.Writer);
    }
}
