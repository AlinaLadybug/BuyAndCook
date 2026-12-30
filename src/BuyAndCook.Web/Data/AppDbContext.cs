using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace BuyAndCook.Web.Data;

public sealed class PlanItem
{
    public required string UserId { get; set; }
    public required string RecipeId { get; set; }
}

public sealed class SavedRecipe
{
    public required string UserId { get; set; }
    public required string RecipeId { get; set; }
}

public enum Meal
{
    Breakfast,
    Lunch,
    Dinner
}

public sealed class CalendarEntry
{
    public required string UserId { get; set; }
    public required DateOnly Date { get; set; }
    public required Meal Meal { get; set; }
    public required string RecipeId { get; set; }
    public required int Servings { get; set; }
}

/// <summary>A calendar day whose dishes are on the shopping list.</summary>
public sealed class ListDay
{
    public required string UserId { get; set; }
    public required DateOnly Date { get; set; }
}

/// <summary>A ticked line of the shopping list, with the amount it had then.</summary>
public sealed class ListTick
{
    public required string UserId { get; set; }
    public required string Product { get; set; }
    public required string Unit { get; set; }
    public required double Quantity { get; set; }
}

/// <summary>A recipe a person added for themselves. No one else sees it.</summary>
public sealed class OwnRecipe
{
    private const string IdPrefix = "own-";

    public required string UserId { get; set; }
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string? SourceUrl { get; set; }
    public string? Author { get; set; }
    public int? Servings { get; set; }
    public int? TotalMinutes { get; set; }
    public required string IngredientsJson { get; set; }
    public required string StepsJson { get; set; }
    public required DateTime CreatedAt { get; set; } // UTC

    public static string NewId() => IdOf(Guid.NewGuid());

    public static string IdOf(Guid id) => IdPrefix + id.ToString("N");

    // No catalogue id starts like this.
    public static bool IsOwnId(string id) => id.StartsWith(IdPrefix, StringComparison.Ordinal);
}

public sealed class SearchWord
{
    public required string UserId { get; set; }
    public required string ProviderId { get; set; }
    public required string Ingredient { get; set; }
    public required string Query { get; set; }
}

public sealed class SilpoSecret
{
    public required string Id { get; set; }
    public required string Payload { get; set; }
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<IdentityUser>(options), IDataProtectionKeyContext
{
    public DbSet<PlanItem> PlanItems => Set<PlanItem>();
    public DbSet<SavedRecipe> SavedRecipes => Set<SavedRecipe>();
    public DbSet<CalendarEntry> CalendarEntries => Set<CalendarEntry>();
    public DbSet<ListDay> ListDays => Set<ListDay>();
    public DbSet<ListTick> ListTicks => Set<ListTick>();
    public DbSet<OwnRecipe> OwnRecipes => Set<OwnRecipe>();
    public DbSet<SearchWord> SearchWords => Set<SearchWord>();
    public DbSet<SilpoSecret> SilpoSecrets => Set<SilpoSecret>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<PlanItem>(item =>
        {
            item.HasKey(x => new { x.UserId, x.RecipeId });
            item.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        builder.Entity<SavedRecipe>(saved =>
        {
            saved.HasKey(x => new { x.UserId, x.RecipeId });
            saved.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        builder.Entity<CalendarEntry>(entry =>
        {
            entry.HasKey(x => new { x.UserId, x.Date, x.Meal, x.RecipeId });
            // By name, so that reordering the enum does not change stored rows.
            entry.Property(x => x.Meal).HasConversion<string>();
            entry.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        builder.Entity<ListDay>(day =>
        {
            day.HasKey(x => new { x.UserId, x.Date });
            day.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        builder.Entity<ListTick>(tick =>
        {
            tick.HasKey(x => new { x.UserId, x.Product, x.Unit });
            tick.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        builder.Entity<OwnRecipe>(own =>
        {
            own.HasKey(x => new { x.UserId, x.Id });
            own.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        builder.Entity<SearchWord>(word =>
        {
            word.HasKey(x => new { x.UserId, x.ProviderId, x.Ingredient });
            word.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        });
    }
}
