using JustDanceServer.Configuration;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.profiles.other;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.spaces;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.spaces._1da01a17_3bc7_4b5d_aedd_70a0915089b0.parties;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v1.users;
using JustDanceServer.Controllers.public_ubiservices.ubi.com.v2;
using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Moq;

using System.Text.Json;
using System.Text.Json.Nodes;

namespace JustDanceServer.Tests.Controllers;

public sealed class SocialApiTests
{
    private readonly Mock<ISessionManager> sessions = new();
    private readonly Mock<IFriendService> friends = new();
    private readonly Session owner = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = Guid.NewGuid() };
    private readonly Session invitee = new() { PlayerId = Guid.NewGuid(), SessionId = Guid.NewGuid(), UbiAppId = Guid.NewGuid() };
    private readonly UbiServicesNotificationHub hub = new();
    private readonly PartyService parties;
    private readonly PresenceService presence;
    private readonly SocialNotificationService social;

    public SocialApiTests()
    {
        Session? first = owner, second = invitee;
        sessions.Setup(value => value.TryGetSessionById(owner.SessionId, out first)).Returns(true);
        sessions.Setup(value => value.TryGetSessionById(invitee.SessionId, out second)).Returns(true);
        friends.Setup(value => value.GetRelationshipsAsync(owner.PlayerId)).ReturnsAsync([new(invitee.PlayerId, "Friends")]);
        friends.Setup(value => value.GetRelationshipsAsync(invitee.PlayerId)).ReturnsAsync([new(owner.PlayerId, "Friends")]);
        parties = new(hub, TimeProvider.System);
        presence = new(parties, TimeProvider.System);
        social = new(friends.Object, parties, hub, TimeProvider.System, NullLogger<SocialNotificationService>.Instance);
    }

    [Fact]
    public async Task InvitationWorkflowAndRevisionedUpdatesMatchClientShapes()
    {
        var party = parties.Create(owner.PlayerId);
        parties.Create(invitee.PlayerId);
        Invitations controller = Configure(new Invitations(parties, sessions.Object, friends.Object), owner);
        Assert.IsType<OkObjectResult>(await controller.Invite(JdNextConstants.GameSpaceId, party.PartyId,
            new(Guid.Empty, invitee.PlayerId, owner.PlayerId)));
        JsonElement sent = Json(controller.GetInvitations(JdNextConstants.GameSpaceId, party.PartyId));
        Assert.Equal(owner.PlayerId, sent.GetProperty("invitations")[0].GetProperty("inviterProfileId").GetGuid());
        Assert.Equal(invitee.PlayerId, sent.GetProperty("invitations")[0].GetProperty("inviteeProfileId").GetGuid());

        var received = Configure(new PartiesRoot(parties, sessions.Object), invitee);
        Assert.Equal(party.PartyId, Json(received.GetInvitations(invitee.PlayerId)).GetProperty("invitations")[0].GetProperty("partyId").GetGuid());
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await controller.UpdateState(JdNextConstants.GameSpaceId, party.PartyId, invitee.PlayerId, new("accepting"))).StatusCode);
        Configure(controller, invitee);
        Assert.IsType<OkObjectResult>(await controller.UpdateState(JdNextConstants.GameSpaceId, party.PartyId, invitee.PlayerId, new("accepting")));

        Members members = Configure(new Members(parties, sessions.Object), invitee);
        JsonElement member = Json(members.UpdateMember(JdNextConstants.GameSpaceId, party.PartyId, invitee.PlayerId, new(1, new JsonObject { ["ready"] = true })));
        Assert.Equal(2, member.GetProperty("revision").GetInt64());
        Assert.True(member.GetProperty("obj").GetProperty("ready").GetBoolean());
        Assert.IsType<ConflictObjectResult>(members.UpdateMember(JdNextConstants.GameSpaceId, party.PartyId, invitee.PlayerId, new(1, new())));

        PartyDetailsController details = Configure(new PartyDetailsController(parties, sessions.Object), owner);
        string revision = Json(details.Get(JdNextConstants.GameSpaceId, party.PartyId)).GetProperty("revision").GetString()!;
        JsonElement updated = Json(details.Update(JdNextConstants.GameSpaceId, party.PartyId, new(invitee.PlayerId, revision, null)));
        Assert.Equal(invitee.PlayerId, updated.GetProperty("ownerProfileId").GetGuid());
        Assert.Equal(JsonValueKind.String, updated.GetProperty("revision").ValueKind);
    }

    [Fact]
    public async Task ConnectionsStatusesAndRelayRejectImpersonation()
    {
        Guid id = Guid.NewGuid();
        using var live = presence.Connect(invitee, id, "https://next.test/contact", [SocialNotificationService.FriendDancerCard]);
        ConnectionsController connections = Configure(new ConnectionsController(sessions.Object, presence, social), owner);
        JsonElement connection = Json(await connections.Get(invitee.PlayerId.ToString(), null, null)).GetProperty("connections")[0];
        Assert.Equal(id, connection.GetProperty("connectionId").GetGuid());
        Assert.Equal(invitee.UbiAppId, connection.GetProperty("applicationId").GetGuid());
        Assert.Equal(JsonValueKind.Object, connection.GetProperty("obj").ValueKind);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(connections.Update(invitee.PlayerId, id, new(new()))).StatusCode);
        Configure(connections, invitee);
        Assert.IsType<OkObjectResult>(connections.Update(invitee.PlayerId, id, new(new JsonObject { ["screen"] = "group" })));

        OnlineStatuses statuses = Configure(new OnlineStatuses(sessions.Object, presence, social), owner);
        Assert.Equal("online", Json(await statuses.GetOnlineStatuses(invitee.PlayerId.ToString())).GetProperty("onlineStatuses")[0].GetProperty("onlineStatus").GetString());
        Configure(statuses, invitee);
        Assert.Equal("offline", Json(statuses.SetStatus(new("offline"))).GetProperty("onlineStatus").GetString());
        Configure(connections, owner);
        Assert.Equal(0, Json(await connections.Get(invitee.PlayerId.ToString(), null, null)).GetProperty("connections").GetArrayLength());
        Assert.Equal("online", Json(statuses.ClearStatus()).GetProperty("onlineStatus").GetString());

        SocialNotificationsController relay = Configure(new SocialNotificationsController(sessions.Object, social), owner);
        Assert.IsType<BadRequestResult>(await relay.Send(invitee.PlayerId, new("PARTY_MEMBER_ADDED", JdNextConstants.GameSpaceId, new JsonObject())));
        Assert.IsType<OkObjectResult>(await relay.Send(invitee.PlayerId,
            new(SocialNotificationService.FriendDancerCard, JdNextConstants.GameSpaceId, JsonValue.Create(owner.PlayerId.ToString()))));
    }

    [Fact]
    public async Task StandardPreferencesPersistWithoutTouchingCardsAndRequireOwner()
    {
        await using SqliteConnection connection = new("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync();
        await using UserDataContext db = new(new DbContextOptionsBuilder<UserDataContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Profiles.Add(new() { Id = owner.PlayerId, Dancercard = new() { Id = owner.PlayerId, Name = "Original" } });
        await db.SaveChangesAsync();
        StandardPreferencesController preferences = Configure(new StandardPreferencesController(db, sessions.Object), owner);
        Assert.True(Json(await preferences.Get(owner.PlayerId, JdNextConstants.GameSpaceId)).GetProperty("crossPlayEnabled").GetBoolean());
        Assert.False(Json(await preferences.Update(owner.PlayerId, JdNextConstants.GameSpaceId, new(false))).GetProperty("crossPlayEnabled").GetBoolean());
        db.ChangeTracker.Clear();
        Assert.False((await db.PlayerSocialPreferences.SingleAsync()).CrossPlayEnabled);
        Assert.Equal("Original", (await db.Profiles.Include(value => value.Dancercard).SingleAsync()).Dancercard.Name);
        Configure(preferences, invitee);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>(await preferences.Update(owner.PlayerId, JdNextConstants.GameSpaceId, new(true))).StatusCode);
    }

    [Fact]
    public void MvcDiscoversSdkWorkflowRoutesWithoutAmbiguousBindings()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddControllers().AddApplicationPart(typeof(Invitations).Assembly);
        using var provider = services.BuildServiceProvider();
        var actions = provider.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items;
        Assert.Contains(actions, action => action is ControllerActionDescriptor descriptor
            && descriptor.ControllerTypeInfo.AsType() == typeof(Invitations)
            && descriptor.AttributeRouteInfo!.Template == "v1/spaces/{spaceId:jdnext}/parties/{partyId:guid}/invitationsWorkflow");
        Assert.Contains(actions, action => action.AttributeRouteInfo?.Template == "v2/profiles/notifications");
        Assert.Contains(actions, action => action.AttributeRouteInfo?.Template == "v1/profiles/connections");
    }

    private static T Configure<T>(T controller, Session session) where T : ControllerBase
    {
        controller.ControllerContext = new() { HttpContext = new DefaultHttpContext() };
        controller.Request.Headers["ubi-sessionid"] = session.SessionId.ToString();
        return controller;
    }

    private static JsonElement Json(IActionResult result)
        => JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value, JsonSerializerOptions.Web);
}
