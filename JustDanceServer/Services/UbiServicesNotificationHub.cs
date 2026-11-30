using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace JustDanceServer.Services;

public sealed record UbiServicesNotification(
    string NotificationType,
    JsonNode Content,
    DateTime DatePosted,
    Guid? SpaceId = null,
    Guid? SourceProfileId = null,
    Guid? SourceApplicationId = null);

public interface IUbiServicesNotificationHub
{
    UbiServicesNotificationSubscription Subscribe(
        Guid profileId,
        IEnumerable<string> notificationTypes,
        IEnumerable<Guid> spaceIds);

    void Publish(IEnumerable<Guid> profileIds, UbiServicesNotification notification);

    bool UpdateNotificationTypes(Guid profileId, Guid connectionId, IEnumerable<string> notificationTypes);
}

public sealed class UbiServicesNotificationSubscription : IDisposable
{
    private readonly Action dispose;
    private readonly Func<UbiServicesNotification, bool> tryPublish;
    private int isDisposed;

    internal UbiServicesNotificationSubscription(
        Guid connectionId,
        ChannelReader<UbiServicesNotification> notifications,
        Func<UbiServicesNotification, bool> tryPublish,
        Action dispose)
    {
        ConnectionId = connectionId;
        Notifications = notifications;
        this.tryPublish = tryPublish;
        this.dispose = dispose;
    }

    public Guid ConnectionId { get; }
    public ChannelReader<UbiServicesNotification> Notifications { get; }

    // Connection-local notifications must not fan out to the profile's other sockets.
    public bool TryPublish(UbiServicesNotification notification)
        => Volatile.Read(ref isDisposed) == 0 && tryPublish(notification);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref isDisposed, 1) == 0)
            dispose();
    }
}

public sealed class UbiServicesNotificationHub : IUbiServicesNotificationHub
{
    private readonly Lock subscriptionLock = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, Subscriber>>
        subscribersByProfile = [];

    public UbiServicesNotificationSubscription Subscribe(
        Guid profileId,
        IEnumerable<string> notificationTypes,
        IEnumerable<Guid> spaceIds)
    {
        Guid subscriptionId = Guid.NewGuid();
        Channel<UbiServicesNotification> channel = Channel.CreateBounded<UbiServicesNotification>(
            new BoundedChannelOptions(256)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });
        Subscriber subscriber = new(
            channel,
            new HashSet<string>(notificationTypes, StringComparer.OrdinalIgnoreCase),
            new HashSet<Guid>(spaceIds));
        // Adding a connection and removing an empty profile must be atomic together:
        // otherwise reconnecting can add to a dictionary that has just been detached.
        lock (subscriptionLock)
        {
            ConcurrentDictionary<Guid, Subscriber> profileSubscribers =
                subscribersByProfile.GetOrAdd(profileId, _ => []);
            profileSubscribers[subscriptionId] = subscriber;
        }

        return new UbiServicesNotificationSubscription(
            subscriptionId,
            channel.Reader,
            subscriber.TryPublish,
            () => Unsubscribe(profileId, subscriptionId, subscriber));
    }

    public void Publish(IEnumerable<Guid> profileIds, UbiServicesNotification notification)
    {
        foreach (Guid profileId in profileIds.Distinct())
        {
            if (!subscribersByProfile.TryGetValue(profileId, out ConcurrentDictionary<Guid, Subscriber>? subscribers))
                continue;

            foreach (Subscriber subscriber in subscribers.Values)
            {
                subscriber.TryPublish(notification);
            }
        }
    }

    public bool UpdateNotificationTypes(Guid profileId, Guid connectionId, IEnumerable<string> notificationTypes)
    {
        if (!subscribersByProfile.TryGetValue(profileId, out ConcurrentDictionary<Guid, Subscriber>? subscribers)
            || !subscribers.TryGetValue(connectionId, out Subscriber? subscriber))
        {
            return false;
        }

        subscriber.SetNotificationTypes(notificationTypes);
        return true;
    }

    private void Unsubscribe(Guid profileId, Guid subscriptionId, Subscriber subscriber)
    {
        subscriber.Channel.Writer.TryComplete();
        lock (subscriptionLock)
        {
            if (!subscribersByProfile.TryGetValue(profileId, out ConcurrentDictionary<Guid, Subscriber>? subscribers))
                return;

            subscribers.TryRemove(subscriptionId, out _);
            if (subscribers.IsEmpty)
                subscribersByProfile.TryRemove(
                    new KeyValuePair<Guid, ConcurrentDictionary<Guid, Subscriber>>(
                        profileId,
                        subscribers));
        }
    }

    private sealed class Subscriber(
        Channel<UbiServicesNotification> channel,
        IReadOnlySet<string> initialNotificationTypes,
        IReadOnlySet<Guid> spaceIds)
    {
        private IReadOnlySet<string> notificationTypes = initialNotificationTypes;

        public Channel<UbiServicesNotification> Channel { get; } = channel;

        public void SetNotificationTypes(IEnumerable<string> types)
            => Volatile.Write(ref notificationTypes, new HashSet<string>(types, StringComparer.OrdinalIgnoreCase));

        public bool TryPublish(UbiServicesNotification notification)
        {
            IReadOnlySet<string> types = Volatile.Read(ref notificationTypes);
            return (types.Count == 0 || types.Contains(notification.NotificationType))
                && (notification.SpaceId is not Guid spaceId
                    || spaceIds.Count == 0
                    || spaceIds.Contains(spaceId))
                && Channel.Writer.TryWrite(notification);
        }
    }
}
