using System.Data.Common;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BuyAndCook.Web.Tests;

public sealed class SavedWaitTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly HeldWrite _held = new();

    public SavedWaitTests()
    {
        using (var db = _database.CreateDbContext())
        {
            db.Users.AddRange(new IdentityUser { Id = "a" }, new IdentityUser { Id = "b" });
            db.SavedRecipes.AddRange(new SavedRecipe { UserId = "a", RecipeId = "old" }, new SavedRecipe { UserId = "b", RecipeId = "other" });
            db.SaveChanges();
        }

        _database.Interceptors = [_held];
    }

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_read_waits_for_the_running_write_of_the_same_user(bool save)
    {
        var store = new UserStore(_database);
        var write = save ? store.SaveRecipeAsync("a", "new") : store.RemoveSavedAsync("a", "old");
        var read = store.GetSavedAsync("a");

        Assert.Equal(new[] { "other" }, await store.GetSavedAsync("b").WaitAsync(TimeSpan.FromSeconds(2)));
        await Task.Delay(100);
        Assert.False(read.IsCompleted);

        _held.Release.SetResult();
        await write;
        Assert.Equal(save ? new[] { "new", "old" } : [], (await read).Order());
        Assert.Equal(0, store.UsersWithSavedWrites);
    }

    [Fact]
    public async Task A_failing_write_does_not_fail_the_read()
    {
        var store = new UserStore(_database);
        var write = store.SaveRecipeAsync("a", "new");
        var read = store.GetSavedAsync("a");

        await Task.Delay(100);
        Assert.False(read.IsCompleted);
        _held.Release.SetException(new InvalidOperationException("refused"));

        await Assert.ThrowsAsync<DbUpdateException>(() => write);
        Assert.Equal(new[] { "old" }, await read.WaitAsync(TimeSpan.FromSeconds(2)));
        // As the pages do after their own failed write.
        Assert.Equal(new[] { "old" }, await store.GetSavedAsync("a").WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(0, store.UsersWithSavedWrites);
    }

    [Fact]
    public async Task A_read_does_not_wait_for_a_hanging_write_past_the_limit()
    {
        var store = new UserStore(_database) { SavedWriteWait = TimeSpan.FromMilliseconds(100) };
        var write = store.SaveRecipeAsync("a", "new");

        var read = store.GetSavedAsync("a");

        Assert.False(read.IsCompleted);
        Assert.Equal(new[] { "old" }, await read.WaitAsync(TimeSpan.FromSeconds(2)));

        _held.Release.SetResult();
        await write;
        Assert.Equal(0, store.UsersWithSavedWrites);
    }

    // Holds every insert and delete until released; reads pass.
    private sealed class HeldWrite : DbCommandInterceptor
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async ValueTask HoldAsync(DbCommand command)
        {
            if (!command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal))
            {
                await Release.Task;
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await HoldAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await HoldAsync(command);
            return result;
        }
    }
}
