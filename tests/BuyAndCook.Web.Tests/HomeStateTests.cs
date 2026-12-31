using System.Reflection;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Components.Pages;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace BuyAndCook.Web.Tests;

/// <summary>States of the home page that a running app passes through too fast to catch: it is driven directly.</summary>
public sealed class HomeStateTests : IDbContextFactory<AppDbContext>, IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly TestDatabase _database = new();
    private readonly Home _page = new();
    private TaskCompletionSource? _gate;

    public AppDbContext CreateDbContext() => _database.CreateDbContext();

    // Only the first read after the gate is set waits.
    public async Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
    {
        var gate = _gate;
        _gate = null;
        if (gate != null)
        {
            await gate.Task;
        }

        return CreateDbContext();
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task A_late_refresh_keeps_a_message_that_appeared_during_it()
    {
        using (var db = CreateDbContext())
        {
            db.Users.Add(new IdentityUser { Id = "a" });
            db.SaveChanges();
        }

        var store = new UserStore(this);
        Set("UserData", store);
        Set("ShoppingListGenerator", new ShoppingListGenerator());
        Set("Logger", NullLogger<Home>.Instance);
        Set("_userId", "a");
        Set("_recipes", new List<Recipe> { new("plov", new()) { Id = "plov" } });
        var gate = new TaskCompletionSource();
        _gate = gate;
        var refresh = (Task)Call("RefreshListAsync")!;

        Call("RefuseGone", "plov");
        gate.SetResult();
        await refresh;

        Assert.Equal("Цей рецепт уже видалено.", Get("_mealPlanError"));

        // The next refresh is about the list again.
        await (Task)Call("RefreshListAsync")!;
        Assert.Equal("", Get("_mealPlanError"));
    }

    // The catalogue did not load, so none of them was acted on; typing in the search rewrites the address.
    [Theory]
    [InlineData("failed=save")]
    [InlineData("added=1")]
    [InlineData("list=1")]
    public async Task Typing_keeps_what_the_address_has_not_told_yet(string parameter)
    {
        var module = new Module();
        Set("NavigationManager", new Address($"http://localhost/?{parameter}"));
        Set("_module", module);
        Set("_userId", "a");
        Call("ReadAddress", $"http://localhost/?{parameter}");
        Set("_query", "soup");

        await (Task)Call("WriteAddressAsync")!;

        Assert.Contains(parameter, module.Written!.Split('?', '&'));
    }

    [Theory]
    [InlineData("added=1")]
    [InlineData("list=1")]
    public async Task A_guest_address_loses_what_there_is_nothing_to_do_with(string parameter)
    {
        var module = new Module();
        Set("NavigationManager", new Address($"http://localhost/?{parameter}"));
        Set("_module", module);
        Set("_recipes", new List<Recipe>());
        Call("ReadAddress", $"http://localhost/?{parameter}");

        await (Task)Call("MatchPanelsToAddressAsync")!;

        Assert.Equal("/", module.Written);
    }

    private sealed class Address : NavigationManager
    {
        public Address(string uri) => Initialize("http://localhost/", uri);
    }

    private sealed class Module : IJSObjectReference
    {
        public string? Written { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "replaceAddress")
            {
                Written = (string)args![0]!;
            }

            return default;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => default;
    }

    private object? Call(string method, params object[] arguments) =>
        typeof(Home).GetMethod(method, Private)!.Invoke(_page, arguments);

    private object? Get(string field) => typeof(Home).GetField(field, Private)!.GetValue(_page);

    private void Set(string name, object? value)
    {
        if (typeof(Home).GetField(name, Private) is { } field)
        {
            field.SetValue(_page, value);
        }
        else
        {
            typeof(Home).GetProperty(name, Private)!.SetValue(_page, value);
        }
    }
}
