using JustDanceServer.Configuration;
using JustDanceServer.Services;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using System.Text.Json;

using ApplicationParametersController = JustDanceServer.Controllers.public_ubiservices.ubi.com.v2.applications.guid.Parameters;

namespace JustDanceServer.Tests.Controllers;

public sealed class Jdu2020DiscoveryTests
{
    private static readonly Guid ApplicationId = new("b9363005-413a-436d-a75c-99c2d7a5d0de");
    private static readonly Guid SessionSpaceId = new("d2aa3e85-8340-462c-bd13-3a88dcfe6a67");
    private static readonly Guid ConfigurationSpaceId = new("43cb82cb-1acf-4654-acf5-6095dbe76ed3");

    [Fact]
    public void DiscoveryTargetDoesNotReplaceTheSessionAndEventsIdentity()
    {
        Assert.True(UbisoftApplicationProfiles.TryGetSessionIdentity(ApplicationId, out var identity));
        Assert.Equal(SessionSpaceId, identity.SpaceId);
        Assert.Equal("switch", identity.PlatformType);

        Assert.True(UbisoftApplicationProfiles.TryGetApplicationTarget(ApplicationId, out var target));
        Assert.Equal(ConfigurationSpaceId, target.SpaceId);
        Assert.True(target.UseDiscoveryHost);
        Assert.True(ModernJduClientProfiles.IsKnownSpaceId(ConfigurationSpaceId));
        Assert.Contains(ApplicationId, UbisoftApplicationProfiles.GetApplicationIdsForTarget(ConfigurationSpaceId));
    }

    [Theory]
    [InlineData("v1")]
    [InlineData("v2")]
    public async Task ApplicationParametersRouteReturnsTheJduTargetAndKeepsTheDiscoveryHost(string version)
    {
        await using var app = CreateApp();
        var response = await SendAsync(app, "GET",
            $"/{version}/applications/{ApplicationId}/parameters?parameterGroups=us-staging,us-sdkClientUrlsPlaceholders,us-sdkClientClub,us-sdkClientFeaturesSwitches,us-sdkClientLogin,us-sdkClientUrls,us-sdkClientChina");

        Assert.Equal(200, response.Status);
        var parameters = response.Body.GetProperty("parameters");
        Assert.Equal(ConfigurationSpaceId, parameters.GetProperty("us-staging").GetProperty("fields").GetProperty("spaceId").GetGuid());
        var placeholders = parameters.GetProperty("us-sdkClientUrlsPlaceholders").GetProperty("fields");
        Assert.Equal("https://{env}public.local.test", placeholders.GetProperty("baseurl_aws").GetProperty("Standard").GetString());
        Assert.Equal("wss://public.local.test", placeholders.GetProperty("baseurl_ws").GetProperty("Standard").GetString());
    }

    [Theory]
    [InlineData("d2aa3e85-8340-462c-bd13-3a88dcfe6a67")]
    [InlineData("43cb82cb-1acf-4654-acf5-6095dbe76ed3")]
    public async Task BothBootstrapSpacesSupportPopulationUpdatesAndGameParameters(string spaceId)
    {
        await using var app = CreateApp();
        var update = await SendAsync(app, "PUT", "/v1/profiles/me/populations/data",
            new { spaceId, data = new { } });
        Assert.Equal(200, update.Status);

        var read = await SendAsync(app, "GET", $"/v1/profiles/me/populations?spaceIds={spaceId}");
        Assert.Equal(200, read.Status);

        foreach (var response in new[] { update, read })
        {
            var populations = response.Body.GetProperty("populations").EnumerateArray().ToArray();
            Assert.Equal(5, populations.Length);
            Assert.All(populations, population => Assert.Equal(Guid.Parse(spaceId), population.GetProperty("spaceId").GetGuid()));
            Assert.Contains(populations, population =>
                population.GetProperty("subject").GetString() == "Environment"
                && population.GetProperty("name").GetString() == "PROD");
            Assert.Contains(populations, population =>
                population.GetProperty("subject").GetString() == "RemoteLogs"
                && population.GetProperty("name").GetString() == "WithoutLogs");
        }

        var configuration = await SendAsync(app, "GET", $"/v1/spaces/{spaceId}/parameters?parameterGroups=jd-serverInfo,jd-constantsHttp");
        Assert.Equal(200, configuration.Status);
        var serverInfo = configuration.Body.GetProperty("parameters").GetProperty("jd-serverInfo");
        Assert.Equal("https://jdu.local.test", serverInfo.GetProperty("fields").GetProperty("url").GetString());
        Assert.Equal("PROD", serverInfo.GetProperty("relatedPopulation").GetProperty("name").GetString());

        var events = await SendAsync(app, "GET", $"/v4/spaces/{spaceId}/configs/events");
        Assert.Equal(200, events.Status);
        Assert.True(events.Body.TryGetProperty("publicConfig", out _));
    }

    [Fact]
    public async Task UnknownApplicationsAndPopulationSpacesRemainRejected()
    {
        await using var app = CreateApp();
        Guid unknown = Guid.NewGuid();
        Assert.Equal(404, (await SendAsync(app, "GET", $"/v1/applications/{unknown}/parameters")).Status);
        Assert.Equal(400, (await SendAsync(app, "PUT", "/v1/profiles/me/populations/data", new { spaceId = unknown })).Status);
    }

    private static WebApplication CreateApp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(ApplicationParametersController).Assembly);
        builder.Services.Configure<RouteOptions>(options =>
        {
            options.ConstraintMap["jdnext"] = typeof(JdNextSpaceRouteConstraint);
            options.ConstraintMap["jdu"] = typeof(JduSpaceRouteConstraint);
        });
        builder.Services.Configure<UrlSettings>(options =>
        {
            options.HostUrl = "next.local.test";
            options.JduHostUrl = "jdu.local.test";
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IClassicJduDiscoveryService, ClassicJduDiscoveryService>();
        return builder.Build();
    }

    private static async Task<(int Status, JsonElement Body)> SendAsync(
        WebApplication app, string method, string path, object? body = null)
    {
        IApplicationBuilder pipeline = ((IApplicationBuilder)app).New();
        pipeline.UseRouting();
        pipeline.UseEndpoints(endpoints => endpoints.MapControllers());

        await using var scope = app.Services.CreateAsyncScope();
        DefaultHttpContext context = new() { RequestServices = scope.ServiceProvider };
        Uri uri = new("https://public.local.test" + path);
        context.Request.Method = method;
        context.Request.Scheme = uri.Scheme;
        context.Request.Host = new HostString(uri.Host);
        context.Request.Path = uri.AbsolutePath;
        context.Request.QueryString = new QueryString(uri.Query);
        context.Request.Headers["Ubi-AppId"] = ApplicationId.ToString();
        context.Request.Headers["ubi-appbuildid"] = "BUILDID_327839";

        byte[] bytes = body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body);
        using MemoryStream input = new(bytes), output = new();
        context.Request.Body = input;
        context.Request.ContentLength = bytes.Length;
        context.Request.ContentType = "application/json";
        context.Response.Body = output;
        await pipeline.Build()(context);

        JsonElement responseBody = output.Length == 0
            ? JsonSerializer.SerializeToElement<object?>(null)
            : context.Response.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true
                ? JsonSerializer.Deserialize<JsonElement>(output.ToArray())
                : JsonSerializer.SerializeToElement(System.Text.Encoding.UTF8.GetString(output.ToArray()));

        return (context.Response.StatusCode, responseBody);
    }
}
