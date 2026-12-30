using System.Data;
using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuyAndCook.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BuyAndCook.Web.Data;

/// <summary>A recipe as a person gives it, before the store has checked it.</summary>
public sealed record OwnRecipeDraft(string? Name, IReadOnlyList<Ingredient?>? Ingredients = null, IReadOnlyList<string?>? Steps = null,
    string? SourceUrl = null, string? Author = null, int? Servings = null, int? TotalMinutes = null);

/// <summary>The limit or rule a draft broke.</summary>
public enum OwnRecipeError
{
    TooManyRecipes,
    InvalidName,
    InvalidSourceUrl,
    InvalidServings,
    InvalidTotalMinutes,
    TooManyIngredients,
    InvalidIngredient,
    TooManySteps,
    StepTooLong,
    TooLarge
}

/// <summary>The id of the stored recipe, or why nothing was stored.</summary>
public sealed record OwnRecipeAdded(string? Id, OwnRecipeError? Error = null);

public sealed partial class UserStore
{
    public const int MaxOwnRecipes = 200;
    public const int MaxNameLength = 200; // of the recipe and of an ingredient
    public const int MaxUnitLength = 50;
    public const int MaxIngredients = 100;
    public const int MaxQuantity = 1_000_000;
    public const int MaxSteps = 60;
    public const int MaxStepLength = 2000;
    public const int MaxOwnRecipeBytes = 64 * 1024;

    // Cyrillic stays as it is: escaped, it would count three times against the size limit.
    private static readonly JsonSerializerOptions Stored = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task<OwnRecipeAdded> AddOwnRecipeAsync(string userId, OwnRecipeDraft draft)
    {
        var name = Clean(draft.Name);
        if (name.Length is 0 or > MaxNameLength)
        {
            return new(null, OwnRecipeError.InvalidName);
        }

        var source = Clean(draft.SourceUrl);
        if (source.Length > 0 && !(Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)))
        {
            return new(null, OwnRecipeError.InvalidSourceUrl);
        }

        if (draft.Servings is < 1 or > 100)
        {
            return new(null, OwnRecipeError.InvalidServings);
        }

        if (draft.TotalMinutes is < 1 or > 10080)
        {
            return new(null, OwnRecipeError.InvalidTotalMinutes);
        }

        if (draft.Ingredients?.Count > MaxIngredients)
        {
            return new(null, OwnRecipeError.TooManyIngredients);
        }

        var ingredients = new List<Ingredient>();
        foreach (var given in draft.Ingredients ?? [])
        {
            var ingredient = new Ingredient(Clean(given?.Name), given?.Quantity ?? 0, Clean(given?.Unit));
            // The names and units go into keys of the database, which have a size limit of their own.
            if (ingredient.Name.Length is 0 or > MaxNameLength || ingredient.Unit.Length > MaxUnitLength
                || !(ingredient.Quantity >= 0 && ingredient.Quantity <= MaxQuantity))
            {
                return new(null, OwnRecipeError.InvalidIngredient);
            }

            ingredients.Add(ingredient);
        }

        var steps = (draft.Steps ?? []).Select(Clean).Where(step => step.Length > 0).ToList();
        if (steps.Count > MaxSteps)
        {
            return new(null, OwnRecipeError.TooManySteps);
        }

        if (steps.Any(step => step.Length > MaxStepLength))
        {
            return new(null, OwnRecipeError.StepTooLong);
        }

        var author = Clean(draft.Author);
        var row = new OwnRecipe
        {
            UserId = userId,
            Id = OwnRecipe.NewId(),
            Name = name,
            SourceUrl = source.Length > 0 ? source : null,
            Author = author.Length > 0 ? author : null,
            Servings = draft.Servings,
            TotalMinutes = draft.TotalMinutes,
            IngredientsJson = JsonSerializer.Serialize(ingredients, Stored),
            StepsJson = JsonSerializer.Serialize(steps, Stored),
            CreatedAt = DateTime.UtcNow
        };
        if (new[] { row.Name, row.SourceUrl, row.Author, row.IngredientsJson, row.StepsJson }
            .Sum(text => Encoding.UTF8.GetByteCount(text ?? "")) > MaxOwnRecipeBytes)
        {
            return new(null, OwnRecipeError.TooLarge);
        }

        // Serializable: two adds at once must not both take the last place.
        return await RetryOwnAsync(async db =>
        {
            if (await db.OwnRecipes.CountAsync(own => own.UserId == userId) >= MaxOwnRecipes)
            {
                return new OwnRecipeAdded(null, OwnRecipeError.TooManyRecipes);
            }

            db.OwnRecipes.Add(row);
            await db.SaveChangesAsync();
            return new OwnRecipeAdded(row.Id);
        });
    }

    /// <summary>Oldest first.</summary>
    public async Task<IReadOnlyList<Recipe>> GetOwnRecipesAsync(string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        var rows = await db.OwnRecipes.AsNoTracking().Where(own => own.UserId == userId)
            .OrderBy(own => own.CreatedAt).ThenBy(own => own.Id).ToListAsync();
        return rows.Select(ToRecipe).ToList();
    }

    public async Task<Recipe?> GetOwnRecipeAsync(string userId, string id)
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.OwnRecipes.FindAsync(userId, id) is { } row ? ToRecipe(row) : null;
    }

    /// <summary>
    /// Removes the recipe with its plan, saved and calendar rows and the list days it leaves empty. All or nothing;
    /// false when the person has no such recipe. The caller forgets the stale ticks.
    /// </summary>
    public Task<bool> DeleteOwnRecipeAsync(string userId, string id) => RetryOwnAsync(async db =>
    {
        if (await db.OwnRecipes.Where(own => own.UserId == userId && own.Id == id).ExecuteDeleteAsync() == 0)
        {
            return false;
        }

        await db.PlanItems.Where(item => item.UserId == userId && item.RecipeId == id).ExecuteDeleteAsync();
        await db.SavedRecipes.Where(item => item.UserId == userId && item.RecipeId == id).ExecuteDeleteAsync();
        var entries = db.CalendarEntries.Where(entry => entry.UserId == userId && entry.RecipeId == id);
        var days = await entries.Select(entry => entry.Date).Distinct().ToListAsync();
        await entries.ExecuteDeleteAsync();
        foreach (var day in days)
        {
            await DropEmptyListDayAsync(db, userId, day);
        }

        return true;
    });

    // PostgreSQL could not serialize two writes, or they locked each other. Nothing else is tried again:
    // a database that does not answer would only be asked over and over. SQLite waits for its lock by itself.
    // EF wraps the failure, so the causes are looked at too.
    private static bool IsWriteConflict(Exception? exception) => exception != null
        && (exception is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected }
            || IsWriteConflict(exception.InnerException));

    private async Task<T> RetryOwnAsync<T>(Func<AppDbContext, Task<T>> write)
    {
        var spent = Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var db = await contexts.CreateDbContextAsync();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                var result = await write(db);
                await transaction.CommitAsync();
                return result;
            }
            // The next try sees what the other write did. The random pause keeps the two from meeting again.
            catch (Exception ex) when (attempt < 8 && spent.Elapsed < TimeSpan.FromSeconds(2) && IsWriteConflict(ex))
            {
                await Task.Delay(Random.Shared.Next(20 * attempt));
            }
        }
    }

    // Line breaks and tabs become spaces, other control characters go.
    private static string Clean(string? text) => new string((text ?? "")
        .Select(c => c is '\t' or '\n' or '\r' ? ' ' : c).Where(c => !char.IsControl(c)).ToArray()).Trim();

    private static Recipe ToRecipe(OwnRecipe row) => new()
    {
        Id = row.Id,
        Name = row.Name,
        SourceUrl = row.SourceUrl ?? "",
        Author = row.Author,
        Servings = row.Servings,
        TotalMinutes = row.TotalMinutes,
        Ingredients = JsonSerializer.Deserialize<List<Ingredient>>(row.IngredientsJson, Stored)!,
        Steps = JsonSerializer.Deserialize<List<string>>(row.StepsJson, Stored)!,
        IsOwn = true
    };
}
