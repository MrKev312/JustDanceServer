using JustDanceServer.Controllers.public_ubiservices.ubi.com.v2;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;

using System.Reflection;

namespace JustDanceServer.Tests.Configuration;

public sealed class OpenApiTests
{
    [Fact]
    public async Task ServerDocumentGeneratesWithoutStartingRuntimeServices()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(Websocket).Assembly.GetName().Name
        });
        typeof(Program).GetMethod("ConfigureServices", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [builder]);

        await using WebApplication app = builder.Build();
        app.MapControllers();

        var descriptions = app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>();
        string[] missingMetadata = descriptions.ApiDescriptionGroups.Items
            .SelectMany(group => group.Items)
            .SelectMany(description => description.ParameterDescriptions
                .Where(parameter => parameter.ModelMetadata is null)
                .Select(parameter => $"{description.HttpMethod} {description.RelativePath}: {parameter.Name}"))
            .ToArray();
        Assert.True(missingMetadata.Length == 0, string.Join(Environment.NewLine, missingMetadata));

        await using var scope = app.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1");
        var document = await provider.GetOpenApiDocumentAsync(CancellationToken.None);
        Assert.NotEmpty(document.Paths);
    }
}
