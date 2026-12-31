using System.Reflection;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Components.Pages;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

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
