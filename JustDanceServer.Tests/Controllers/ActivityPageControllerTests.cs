using JustDanceServer.JustDanceClasses.Database;
using JustDanceServer.Services;
using JustDanceServer.Utilities;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using ActivityPageController = JustDanceServer.Controllers.prod_next.just_dance.com.editorial.v1.activity_page.formatVersion.V0;

using Moq;

using System.Collections.Immutable;
using System.Text.Json;

namespace JustDanceServer.Tests.Controllers;

public class ActivityPageControllerTests
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [Fact]
    public void ActivityPageController_ExposesPcDebugCarouselRoute()
    {
        string[] routeTemplates = typeof(ActivityPageController)
            .GetCustomAttributes(typeof(RouteAttribute), inherit: false)
            .Cast<RouteAttribute>()
            .Select(attribute => attribute.Template)
            .ToArray()!;

        Assert.Contains("editorial/v1/activity-page/formatVersion/v0", routeTemplates);
        Assert.Contains("carousel/v3/activity-page/formatVersion/v0", routeTemplates);
    }

    [Fact]
    public async Task GetActivityPage_WhenCarouselV3Request_ReturnsLegacyListShape()
    {
        Guid categoryId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid songId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        ActivityPageResponse activityPage = new()
        {
            Categories = ImmutableDictionary<Guid, ICategory>.Empty.Add(
                categoryId,
                new CarouselCategory
                {
                    CategoryName = "RecentlyAdded",
                    TitleId = new OasisTag(new LocalizedString(1234, "Recently Added")),
                    RecommendedItemType = "map",
                    ItemList = [new MapTag { Guid = songId }]
                }),
            CategoryModifiers = [new PositionModifier("carousel", categoryId, 0)]
        };

        Mock<IJdNextDiscoveryService> discovery = new();
        discovery.Setup(service => service.GetActivityPageAsync(It.IsAny<PlayerRequestContext>())).ReturnsAsync(activityPage);
        ActivityPageController controller = new(discovery.Object, Mock.Of<ISessionManager>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        controller.ControllerContext.HttpContext.Request.Path = "/carousel/v3/activity-page/formatVersion/v0";

        OkObjectResult result = Assert.IsType<OkObjectResult>(await controller.GetActivityPage());
        JsonElement body = JsonSerializer.SerializeToElement(
            result.Value,
            SerializerOptions);

        JsonElement categories = body.GetProperty("categories");
        Assert.Equal(JsonValueKind.Array, categories.ValueKind);

        JsonElement category = categories.EnumerateArray().Single();
        Assert.Equal(categoryId, category.GetProperty("id").GetGuid());
        Assert.Equal("carousel", category.GetProperty("type").GetString());
        Assert.Equal(1234, category.GetProperty("titleId").GetInt32());

        JsonElement item = category.GetProperty("itemList").EnumerateArray().Single();
        Assert.Equal(songId, item.GetProperty("id").GetGuid());
        Assert.Equal("map", item.GetProperty("type").GetString());

        JsonElement modifier = body.GetProperty("categoryModifiers").EnumerateArray().Single();
        Assert.Equal("position", modifier.GetProperty("name").GetString());
        Assert.Equal("carousel", modifier.GetProperty("itemTypeToModify").GetString());
    }
}
