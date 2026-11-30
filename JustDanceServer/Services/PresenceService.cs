using JustDanceServer.Configuration;

using System.Text.Json.Nodes;

namespace JustDanceServer.Services;

public sealed record PresenceConnectionInfo(
    Guid ConnectionId,
    Guid ProfileId,
    Guid ApplicationId,
    string ContactUrl,
    string ContactProtocol,
    DateTime CreatedDate,
    DateTime LastModifiedDate,
    JsonObject Obj,
    string[] MessageTypes);

public sealed record OnlineStatusConnection(
    Guid ApplicationId,
    Guid ConnectionProfileId,
    DateTime CreatedAt,
    DateTime LastModifiedAt,
    string StagingSpaceId = "");

public sealed record PlayerOnlineStatus(
    Guid UserId,
    string OnlineStatus,
    bool ManuallySet,
    IReadOnlyList<OnlineStatusConnection> Connections);

/// <summary>Live notification connections, independent of the lifetime of login tickets.</summary>
public sealed class PresenceService(IPartyService parties, TimeProvider clock)
{
    public static readonly TimeSpan ReconnectGrace = TimeSpan.FromSeconds(15);
    private static readonly HashSet<Guid> PartyApplications =
        [.. UbisoftApplicationProfiles.GetApplicationIdsForTarget(JdNextConstants.GameSpaceId)];

    private readonly Lock stateLock = new();
    private readonly Dictionary<Guid, Connection> connections = [];
    private readonly Dictionary<Guid, DateTimeOffset> disconnected = [];
    private readonly Dictionary<Guid, string> manualStatuses = [];

    public PresenceRegistration Connect(Session session, Guid connectionId, string contactUrl, IEnumerable<string> messageTypes)
    {
        lock (stateLock)
        {
            DateTime now = clock.GetUtcNow().UtcDateTime;
            PresenceRegistration registration = new(() => Disconnect(connectionId));
            connections.Add(connectionId, new(session.SessionId, registration, new(
                connectionId, session.PlayerId, session.UbiAppId, contactUrl, "websocket",
                now, now, new(), [.. messageTypes.Distinct(StringComparer.OrdinalIgnoreCase)])));
            if (PartyApplications.Contains(session.UbiAppId))
                disconnected.Remove(session.PlayerId);
            return registration;
        }
    }

    private void Disconnect(Guid connectionId)
    {
        lock (stateLock)
        {
            if (!connections.Remove(connectionId, out Connection? connection))
                return;

            Guid profileId = connection.Info.ProfileId;
            if (PartyApplications.Contains(connection.Info.ApplicationId)
                && !connections.Values.Any(value => value.Info.ProfileId == profileId && PartyApplications.Contains(value.Info.ApplicationId)))
                disconnected[profileId] = clock.GetUtcNow().Add(ReconnectGrace);
        }
    }

    public void RemoveSession(Guid sessionId)
    {
        Connection[] removed;
        lock (stateLock)
        {
            removed = [.. connections.Values.Where(value => value.SessionId == sessionId)];
            foreach (Connection connection in removed)
                Disconnect(connection.Info.ConnectionId);
        }

        foreach (Connection connection in removed)
            connection.Registration.Revoke();
    }

    public PlayerOnlineStatus GetStatus(Guid profileId)
    {
        lock (stateLock)
        {
            OnlineStatusConnection[] live = [.. connections.Values
                .Where(value => value.Info.ProfileId == profileId)
                .Select(value => new OnlineStatusConnection(value.Info.ApplicationId, profileId,
                    value.Info.CreatedDate, value.Info.LastModifiedDate))];
            string? manual = manualStatuses.GetValueOrDefault(profileId);
            string status = live.Length == 0 ? "offline" : manual ?? "online";
            // Appearing offline must not reveal live connections to other players.
            return new(profileId, status, manual is not null, status == "offline" ? [] : live);
        }
    }

    public bool SetManualStatus(Guid profileId, string? status)
    {
        if (status is not (null or "offline" or "away" or "dnd"))
            return false;

        lock (stateLock)
        {
            if (status is null)
                manualStatuses.Remove(profileId);
            else
                manualStatuses[profileId] = status;
            return true;
        }
    }

    public IReadOnlyList<PresenceConnectionInfo> GetConnections(IReadOnlySet<Guid> profiles, Guid requestingProfile)
    {
        lock (stateLock)
        {
            return [.. connections.Values.Select(value => value.Info)
                .Where(info => profiles.Contains(info.ProfileId)
                    && (info.ProfileId == requestingProfile || manualStatuses.GetValueOrDefault(info.ProfileId) != "offline"))
                .OrderBy(info => info.CreatedDate).ThenBy(info => info.ConnectionId)
                .Select(info => info with { Obj = (JsonObject)info.Obj.DeepClone(), MessageTypes = [.. info.MessageTypes] })];
        }
    }

    public bool UpdateMetadata(Guid profileId, Guid connectionId, JsonObject metadata)
    {
        lock (stateLock)
        {
            if (!connections.TryGetValue(connectionId, out Connection? connection) || connection.Info.ProfileId != profileId)
                return false;

            connections[connectionId] = connection with
            {
                Info = connection.Info with { Obj = (JsonObject)metadata.DeepClone(), LastModifiedDate = clock.GetUtcNow().UtcDateTime }
            };
            return true;
        }
    }

    public void UpdateMessageTypes(Guid profileId, Guid connectionId, string[] types)
    {
        lock (stateLock)
        {
            if (connections.TryGetValue(connectionId, out Connection? connection) && connection.Info.ProfileId == profileId)
                connections[connectionId] = connection with
                {
                    Info = connection.Info with { MessageTypes = [.. types], LastModifiedDate = clock.GetUtcNow().UtcDateTime }
                };
        }
    }

    public void SweepDisconnected()
    {
        lock (stateLock)
        {
            foreach (Guid profileId in disconnected.Where(pair => pair.Value <= clock.GetUtcNow()).Select(pair => pair.Key).ToArray())
            {
                // Connect takes the same lock, so a reconnect cannot race the removal.
                parties.HandleDisconnect(profileId);
                disconnected.Remove(profileId);
                if (!connections.Values.Any(value => value.Info.ProfileId == profileId))
                    manualStatuses.Remove(profileId);
            }
        }
    }

    private sealed record Connection(Guid SessionId, PresenceRegistration Registration, PresenceConnectionInfo Info);
}

public sealed class PresenceRegistration(Action disconnect) : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private int disposed;

    public CancellationToken Revoked => cancellation.Token;

    internal void Revoke()
    {
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The socket may have closed concurrently.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        disconnect();
        cancellation.Dispose();
    }
}

public sealed class SocialMaintenanceService(
    PresenceService presence,
    PartyService parties,
    TimeProvider clock,
    ILogger<SocialMaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            // An exception escaping ExecuteAsync stops the whole host, so isolate each
            // step and retry on the next tick.
            try
            {
                presence.SweepDisconnected();
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Presence sweep failed; retrying next tick.");
            }

            try
            {
                parties.PruneExpired();
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Party pruning failed; retrying next tick.");
            }
        }
    }
}
