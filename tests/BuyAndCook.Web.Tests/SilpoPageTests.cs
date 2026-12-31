using System.Runtime.ExceptionServices;
using System.Security.Claims;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Components.Pages;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace BuyAndCook.Web.Tests;

/// <summary>The page is rendered on its own: it loads after the first render, which a plain request never reaches.</summary>
public sealed class SilpoPageTests : IDbContextFactory<AppDbContext>, IDisposable
{
    private readonly TestDatabase _database = new();

    public AppDbContext CreateDbContext() => _database.CreateDbContext();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData("plov")]
    [InlineData("own-1")]
    public async Task An_unreadable_catalogue_is_said_with_or_without_an_own_recipe(string recipeId)
    {
        using (var db = CreateDbContext())
        {
            db.Users.Add(new() { Id = "a" });
            db.PlanItems.Add(new() { UserId = "a", RecipeId = recipeId });
            db.SaveChanges();
        }

        using var services = new ServiceCollection()
            .AddSingleton(new UserStore(this))
            .AddSingleton<ShoppingListGenerator>()
            .AddSingleton<IRecipeProvider, Broken>()
            .AddSingleton<RecipeLibrary>()
            .AddSingleton<ISilpoMcp, StubSilpoMcp>()
            .AddSingleton<SilpoShop>()
            .AddSingleton(new SilpoMcpSettings { UseStub = true })
            .AddSingleton(new SilpoTokenStore(this, new EphemeralDataProtectionProvider()))
            .AddSingleton<AuthenticationStateProvider, SignedIn>()
            .AddSingleton<AntiforgeryStateProvider, NoAntiforgery>()
            .AddSingleton<IJSRuntime, NoScript>()
            .AddLogging()
            .BuildServiceProvider();
        using var renderer = new PageRenderer(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
            Assert.Contains("Не вдалося завантажити рецепти, тому список покупок не зібрати.", await renderer.ShowAsync()));
    }

#pragma warning disable BL0006 // the render tree is read to see what the person would see
    private sealed class PageRenderer(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public async Task<string> ShowAsync()
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(SilpoPage)));
            await RenderRootComponentAsync(id);
            // The load runs after the first render.
            for (var i = 0; ; i++)
            {
                var frames = GetCurrentRenderTreeFrames(id);
                var text = string.Concat(frames.Array.Take(frames.Count).Select(frame => frame.FrameType switch
                {
                    RenderTreeFrameType.Text => frame.TextContent,
                    RenderTreeFrameType.Markup => frame.MarkupContent,
                    _ => ""
                }));
                if (text.Contains("Не вдалося") || i == 100)
                {
                    return text;
                }

                await Task.Delay(20);
            }
        }

        protected override void HandleException(Exception exception) => ExceptionDispatchInfo.Throw(exception);

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
    }
#pragma warning restore BL0006

    private sealed class Broken : IRecipeProvider
    {
        public Task<IReadOnlyList<Recipe>> GetRecipesAsync() => throw new InvalidDataException("broken");
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "a")], "test"))));
    }

    private sealed class NoAntiforgery : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => null;
    }

    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new JSException("no browser");

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<T>(identifier, args);
    }
}
