using FinanceManager.Application.Shared.Ai;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Ai.Entities;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Administration.Controllers;

[Trait("Category", "Integration")]
public class SharedAiConfigurationTests
{
    [Fact]
    public async Task FirstLoadAsGuest_ReturnsMainSettingsForGuestAndOtherUsers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = new FinanceManagerApiTestApp();
        using var mainScope = app.Services.CreateScope();
        await SeedAsync(mainScope, "main", ct);

        var request = app.Services.GetRequiredService<IHttpContextAccessor>();
        var service = app.Services.GetRequiredService<IAiConfigurationService>();
        request.HttpContext = GuestContext();
        try
        {
            using var guestScope = app.Services.CreateScope();
            await SeedAsync(guestScope, "guest", ct);
            await service.GetAllProvidersAsync(ct);
        }
        finally
        {
            request.HttpContext = null;
        }

        await AssertMainSettingsAsync(service, ct);
    }

    [Fact]
    public async Task SavesAsGuest_WriteOnlyToMainDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = new FinanceManagerApiTestApp();
        using var mainScope = app.Services.CreateScope();
        var main = mainScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var request = app.Services.GetRequiredService<IHttpContextAccessor>();
        var service = app.Services.GetRequiredService<IAiConfigurationService>();
        request.HttpContext = GuestContext();
        try
        {
            await service.SaveProviderAsync(new() { ProviderName = "OpenRouter", IsEnabled = true }, ct);
            await service.SaveFallbackEntriesAsync([new() { ProviderName = "OpenRouter", Model = "fallback" }], ct);
            var model = new AiProviderModel { ProviderName = "OpenRouter", ModelName = "first" };
            await service.AddModelAsync(model, ct);
            Assert.Equal("first", Assert.Single(await service.GetAllModelsAsync(ct)).ModelName);

            model.ModelName = "updated";
            await service.UpdateModelAsync(model, ct);
            Assert.Equal("updated", Assert.Single(await service.GetAllModelsAsync(ct)).ModelName);

            Assert.True(Assert.Single(main.AiProviderConfigurations).IsEnabled);
            Assert.Equal("fallback", Assert.Single(main.AiFallbackEntries).Model);
            Assert.Equal("updated", Assert.Single(main.AiProviderModels).ModelName);

            await service.DeleteModelAsync(model.Id, ct);
            using var guestScope = app.Services.CreateScope();
            var guest = guestScope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Empty(guest.AiProviderConfigurations);
            Assert.Empty(guest.AiFallbackEntries);
            Assert.Empty(guest.AiProviderModels);
        }
        finally
        {
            request.HttpContext = null;
        }

        using var scopeAfterDelete = app.Services.CreateScope();
        Assert.Empty(scopeAfterDelete.ServiceProvider.GetRequiredService<AppDbContext>().AiProviderModels);
        Assert.Empty(await service.GetAllModelsAsync(ct));
    }

    private static DefaultHttpContext GuestContext() => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, "123"), new(GuestClaims.IsGuest, "true")], "test")),
    };

    private static async Task SeedAsync(IServiceScope scope, string name, CancellationToken ct)
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AiProviderConfigurations.Add(new() { ProviderName = name });
        db.AiFallbackEntries.Add(new() { ProviderName = name, Model = name });
        db.AiProviderModels.Add(new() { ProviderName = name, ModelName = name });
        await db.SaveChangesAsync(ct);
    }

    private static async Task AssertMainSettingsAsync(IAiConfigurationService service, CancellationToken ct)
    {
        Assert.Equal("main", Assert.Single(await service.GetAllProvidersAsync(ct)).ProviderName);
        Assert.Equal("main", Assert.Single(await service.GetFallbackEntriesAsync(ct)).Model);
        Assert.Equal("main", Assert.Single(await service.GetAllModelsAsync(ct)).ModelName);
    }
}