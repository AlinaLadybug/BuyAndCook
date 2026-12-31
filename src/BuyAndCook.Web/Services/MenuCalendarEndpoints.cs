using System.Globalization;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.Antiforgery;

namespace BuyAndCook.Web.Services;

/// <summary>Putting a ready menu into the calendar: what the preview page and its form post share.</summary>
public static class MenuCalendarEndpoints
{
    /// <summary>The dishes of the menu on their days of the week that starts on <paramref name="monday"/>.</summary>
    public static List<(DateOnly Date, Meal Meal, string RecipeId, bool Available)> Dishes(
        Menu menu, IEnumerable<Recipe> recipes, DateOnly monday)
    {
        var known = recipes.Select(recipe => recipe.Id).ToHashSet();
        return menu.Dishes.Select(dish => (monday.AddDays(dish.Day - 1),
            dish.Meal switch { "breakfast" => Meal.Breakfast, "lunch" => Meal.Lunch, _ => Meal.Dinner },
            dish.RecipeId, dish.Available && known.Contains(dish.RecipeId))).ToList();
    }

    public static bool TryWeek(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
        && date >= UserStore.FirstTargetDate && date <= UserStore.LastDate;

    public static bool TryServings(string? value, out int servings) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out servings) && servings is >= 1 and <= 20;

    public static void MapMenuCalendar(this WebApplication app) =>
        app.MapPost("/menus/{id}/calendar/add", async (string id, HttpContext context, IAntiforgery antiforgery,
            IMenuProvider menus, IRecipeProvider recipes, UserStore store, ILogger<UserStore> logger) =>
        {
            // The client names the menu; its dishes are read here.
            var page = $"/menus/{Uri.EscapeDataString(id)}/calendar";
            var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync() : FormCollection.Empty;
            var (week, asked) = (form["week"].ToString(), form["servings"].ToString());
            var list = form["list"].Count > 0;
            var back = $"{page}?week={Uri.EscapeDataString(week)}&servings={Uri.EscapeDataString(asked)}{(list ? "&list=1" : "")}";
            // Signed out since the preview: after sign-in the person is back at what they chose, not at this address.
            if (context.User.Identity?.IsAuthenticated != true)
            {
                return Results.LocalRedirect($"/login?returnUrl={Uri.EscapeDataString(back)}");
            }

            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            Menu? menu;
            try
            {
                menu = (await menus.GetMenusAsync()).FirstOrDefault(found => found.Id == id);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Adding a menu to the calendar failed");
                // A preview saves nothing: the page itself says that it cannot read.
                return Results.LocalRedirect(form.ContainsKey("show") ? back : back + "&error=save");
            }

            if (menu == null)
            {
                return Results.NotFound();
            }

            // Only the preview was asked for.
            if (form.ContainsKey("show"))
            {
                return Results.LocalRedirect(back);
            }

            // Nothing is written that was not shown: the fields may have changed since the preview.
            if (!form.TryGetValue("shownWeek", out var shownWeek) || shownWeek.ToString() != week
                || !form.TryGetValue("shownServings", out var shownServings) || shownServings.ToString() != asked)
            {
                return Results.LocalRedirect(back + "&changed=1");
            }

            // The page says what is wrong with the values.
            if (!TryWeek(week, out var date) || !TryServings(asked, out var servings))
            {
                return Results.LocalRedirect(back);
            }

            var monday = UserStore.Monday(date);
            try
            {
                var catalogue = await recipes.GetRecipesAsync();
                var dishes = Dishes(menu, catalogue, monday)
                    .Where(dish => dish.Available).Select(dish => (dish.Date, dish.Meal, dish.RecipeId)).ToList();
                if (dishes.Count == 0)
                {
                    return Results.LocalRedirect(back);
                }

                var done = await store.AddDishesAsync(SilpoSignInEndpoints.UserId(context.User)!, dishes, servings, list,
                    catalogue.Select(recipe => recipe.Id).ToList());
                return Results.LocalRedirect(string.Create(CultureInfo.InvariantCulture,
                    $"/calendar?week={monday:yyyy-MM-dd}&added={done.Added.Count}&there={done.AlreadyThere.Count}{(list ? "&listed=1" : "")}"));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Adding a menu to the calendar failed");
                return Results.LocalRedirect(back + "&error=save");
            }
        });
}
