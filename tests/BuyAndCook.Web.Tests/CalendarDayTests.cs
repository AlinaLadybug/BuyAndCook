using System.Reflection;
using System.Runtime.ExceptionServices;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Application.Services;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Components.Pages;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace BuyAndCook.Web.Tests;

/// <summary>A calendar left open over midnight. The page is rendered on its own, with a clock the test moves.</summary>
public sealed class CalendarDayTests : IDbContextFactory<AppDbContext>, IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly Clock _clock = new();
    private int _contexts;

    public AppDbContext CreateDbContext()
    {
        _contexts++;
        return _database.CreateDbContext();
    }

    public void Dispose() => _database.Dispose();

    // Kyiv is two hours ahead of UTC in winter: each pair is a minute before and after midnight there.
    [Theory]
    [InlineData("2026-12-30T21:59Z", "2026-12-30T22:01Z", "day-2", "day-3")]
    [InlineData("2027-01-03T21:59Z", "2027-01-03T22:01Z", "day-6", null)] // Sunday to Monday: today left the shown week
    public async Task The_new_day_shows_when_the_person_returns_and_nothing_is_read(string before, string after, string marked, string? then)
    {
        using var services = Services(new Script());
        using var renderer = new Renderer_(services);
        _clock.Now = DateTimeOffset.Parse(before);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.ShowAsync();
            Assert.Equal(marked, renderer.Today());

            _clock.Now = DateTimeOffset.Parse(after);
            var read = _contexts;
            renderer.Page.Returned();

            Assert.Equal(then, renderer.Today());
            Assert.Equal(read, _contexts);
            if (then == null)
            {
                // "До сьогодні" pressed on a page drawn before midnight: there is no such day to go to.
                await CallAsync(renderer.Page, "FocusTodayAsync");
                // "Поточний тиждень" on the same address.
                await CallAsync(renderer.Page, "ShowCurrentWeekAsync");
                renderer.Page.Returned();
                Assert.Equal("day-0", renderer.Today());
            }
        });
    }

    [Theory]
    [InlineData("Home.razor.js")]
    [InlineData("CalendarPage.razor.js")]
    [InlineData("watch")]
    public async Task Leaving_while_the_scripts_load_leaves_nothing_behind(string slow)
    {
        _clock.Now = DateTimeOffset.Parse("2026-12-30T12:00Z");
        var script = new Script { Slow = slow };
        using var services = Services(script);
        using var renderer = new Renderer_(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.ShowAsync();
            await renderer.Page.DisposeAsync();
            script.Answer.SetResult();
            await Task.Yield();
        });

        Assert.Equal(script.Calls("import"), script.Calls("dispose").Where(name => name != "watcher"));
        Assert.Equal(script.Calls("watch"), script.Calls("stop").Select(_ => "CalendarPage.razor.js"));
        Assert.Equal(script.Calls("watch").Count(), script.Calls("dispose").Count(name => name == "watcher"));
    }

    [Fact]
    public async Task A_day_listed_only_for_a_recipe_that_is_gone_is_not_shown_as_listed_after_an_add()
    {
        _clock.Now = DateTimeOffset.Parse("2026-12-30T12:00Z");
        var day = new DateOnly(2026, 12, 30);
        var store = new UserStore(this);
        using (var db = _database.CreateDbContext())
        {
            db.Users.Add(new() { Id = "a" });
            db.SaveChanges();
        }

        await store.SetCalendarEntryAsync("a", day, Meal.Lunch, "gone", 1);
        await store.AddListDayAsync("a", day);
        using var services = Services(new Script());
        using var renderer = new Renderer_(services);

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.ShowAsync();
            await CallAsync(renderer.Page, "OpenAsync", day, Meal.Dinner);
            await CallAsync(renderer.Page, "AddAsync", recipe: "plov");

            var listed = (HashSet<DateOnly>)typeof(CalendarPage)
                .GetField("_listDays", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer.Page)!;
            Assert.Empty(listed);
        });

        Assert.Empty(await store.GetListDaysAsync("a"));
    }

    private ServiceProvider Services(Script script) => new ServiceCollection()
        .AddSingleton<TimeProvider>(_clock)
        .AddSingleton(new UserStore(this))
        .AddSingleton<ShoppingListGenerator>()
        .AddSingleton<IRecipeProvider, OneRecipe>()
        .AddSingleton<RecipeLibrary>()
        .AddSingleton<IMenuProvider, NoMenus>()
        .AddSingleton<AuthenticationStateProvider, SignedIn>()
        .AddSingleton<AntiforgeryStateProvider, NoAntiforgery>()
        .AddSingleton<NavigationManager, Address>()
        .AddSingleton<IJSRuntime>(script)
        .AddLogging()
        .BuildServiceProvider();

    // With a recipe, it is chosen first, as in the dialog.
    private static Task CallAsync(CalendarPage page, string method, DateOnly? day = null, Meal meal = default, string? recipe = null)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        if (recipe != null)
        {
            typeof(CalendarPage).GetMethod("Choose", hidden)!.Invoke(page, [recipe]);
        }

        return (Task)typeof(CalendarPage).GetMethod(method, hidden)!.Invoke(page, day == null ? null : [day, meal])!;
    }

#pragma warning disable BL0006 // the render tree is read to see what the person would see
    private sealed class Renderer_(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        private int _id;

        public CalendarPage Page { get; private set; } = null!;

        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        public Task ShowAsync()
        {
            Page = (CalendarPage)InstantiateComponent(typeof(CalendarPage));
            _id = AssignRootComponentId(Page);
            return RenderRootComponentAsync(_id);
        }

        /// <summary>The heading id of the day marked as today.</summary>
        public string? Today()
        {
            var frames = GetCurrentRenderTreeFrames(_id);
            for (var i = 0; i < frames.Count; i++)
            {
                if (frames.Array[i] is not { FrameType: RenderTreeFrameType.Element, ElementName: "section" })
                {
                    continue;
                }

                var attributes = frames.Array.Skip(i + 1).TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute)
                    .ToDictionary(frame => frame.AttributeName, frame => frame.AttributeValue);
                if (attributes.GetValueOrDefault("aria-current") as string == "date")
                {
                    return (string)attributes["aria-labelledby"]!;
                }
            }

            return null;
        }

        protected override void HandleException(Exception exception) => ExceptionDispatchInfo.Throw(exception);

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
    }
#pragma warning restore BL0006

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class OneRecipe : IRecipeProvider
    {
        public Task<IReadOnlyList<Recipe>> GetRecipesAsync() =>
            Task.FromResult<IReadOnlyList<Recipe>>([new Recipe { Id = "plov", Name = "Плов" }]);
    }

    private sealed class NoMenus : IMenuProvider
    {
        public Task<IReadOnlyList<Menu>> GetMenusAsync() => Task.FromResult<IReadOnlyList<Menu>>([]);
    }

    private sealed class SignedIn : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new(new System.Security.Claims.ClaimsIdentity([new(System.Security.Claims.ClaimTypes.NameIdentifier, "a")], "test"))));
    }

    private sealed class NoAntiforgery : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => null;
    }

    private sealed class Address : NavigationManager
    {
        public Address() => Initialize("http://localhost/", "http://localhost/calendar");
    }

    /// <summary>The browser's side: records what was loaded and let go. The answer named in Slow waits.</summary>
    private sealed class Script : IJSRuntime
    {
        private readonly List<(string Call, string Name)> _log = [];

        public string? Slow { get; init; }

        public TaskCompletionSource Answer { get; } = new();

        public IEnumerable<string> Calls(string call) => _log.Where(entry => entry.Call == call).Select(entry => entry.Name).Order();

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            RunAsync<T>(identifier, identifier == "import" ? Path.GetFileName((string)args![0]!) : "");

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<T>(identifier, args);

        private async ValueTask<T> RunAsync<T>(string call, string name)
        {
            _log.Add((call, name));
            if (Slow == (call == "import" ? name : call))
            {
                await Answer.Task;
            }

            return typeof(T) == typeof(IJSObjectReference)
                ? (T)(object)new Reference(this, call == "import" ? name : "watcher")
                : default!;
        }

        private sealed class Reference(Script script, string name) : IJSObjectReference
        {
            public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => script.RunAsync<T>(identifier, name);

            public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
                InvokeAsync<T>(identifier, args);

            public ValueTask DisposeAsync()
            {
                script._log.Add(("dispose", name));
                return ValueTask.CompletedTask;
            }
        }
    }
}
