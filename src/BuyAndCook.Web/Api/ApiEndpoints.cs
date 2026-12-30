using System.Globalization;
using BuyAndCook.Application.Abstractions;
using BuyAndCook.Application.Services;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Silpo;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace BuyAndCook.Web.Api;

/// <summary>The routes of docs/CONTRACT.md.</summary>
public static class ApiEndpoints
{
    public static void MapApi(this WebApplication app, bool useStub)
    {
        var api = app.MapGroup("/api").RequireCors(ApiSetup.Cors);
        api.MapGroup("/auth").RequireRateLimiting(ApiSetup.AuthLimit)
            .AddEndpointFilter(async (context, next) =>
            {
                // Identity's signed-in routes (manage/*) take a token whose stamp a password reset has changed.
                if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAuthorizeData>() == null)
                {
                    return await next(context);
                }

                var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInManager<IdentityUser>>();
                return await signIn.ValidateSecurityStampAsync(context.HttpContext.User) == null ? Results.Unauthorized() : await next(context);
            })
            .MapIdentityApi<IdentityUser>()
            // The password is restored only on the website: these would take the code of its letter past its
            // clean-up, and even with the feature off.
            .Add(endpoint =>
            {
                if (((RouteEndpointBuilder)endpoint).RoutePattern.RawText is { } route
                    && (route.EndsWith("/forgotPassword") || route.EndsWith("/resetPassword")))
                {
                    endpoint.RequestDelegate = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return Task.CompletedTask;
                    };
                }
            });

        api.MapGet("/recipes", async (IRecipeProvider recipes) => (await recipes.GetRecipesAsync())
            .Select(recipe => new { recipe.Id, recipe.Name, recipe.ImageUrl, IngredientCount = recipe.Ingredients.Count }));

        api.MapGet("/recipes/{id}", async (string id, HttpContext context, IRecipeProvider recipes, UserManager<IdentityUser> users,
            SignInManager<IdentityUser> signIn) =>
        {
            if ((await recipes.GetRecipesAsync()).FirstOrDefault(recipe => recipe.Id == id) is not { } recipe)
            {
                return Results.NotFound();
            }

            // Under /api the default scheme reads only the bearer token, so the website cookie is asked for by name.
            var hasHeader = context.Request.Headers.Authorization.Count > 0;
            // A rejected token must not pass as a guest, even beside a cookie: the app refreshes on 401.
            // A bearer token outlives a deleted account or a password reset by up to an hour.
            if (hasHeader && await signIn.ValidateSecurityStampAsync(context.User) == null)
            {
                return Results.Unauthorized();
            }

            // The cookie of a deleted account still authenticates for a while: such a visitor is a guest.
            var cookie = hasHeader ? null : (await context.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Principal;
            var isSignedIn = hasHeader || (cookie != null && await users.GetUserAsync(cookie) != null);

            // Guests get no cooking steps. A copy: the recipe itself is shared by all requests.
            return Results.Ok(isSignedIn ? recipe : new Domain.Models.Recipe
            {
                Id = recipe.Id,
                Name = recipe.Name,
                ImageUrl = recipe.ImageUrl,
                SourceUrl = recipe.SourceUrl,
                Author = recipe.Author,
                Servings = recipe.Servings,
                TotalMinutes = recipe.TotalMinutes,
                Ingredients = recipe.Ingredients
            });
        });

        var signedIn = api.MapGroup("").RequireAuthorization();
        // A bearer token outlives a deleted account or a password reset by up to an hour.
        signedIn.AddEndpointFilter(async (context, next) =>
        {
            var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInManager<IdentityUser>>();
            return await signIn.ValidateSecurityStampAsync(context.HttpContext.User) == null ? Results.Unauthorized() : await next(context);
        });

        signedIn.MapDelete("/account", async (HttpContext context, UserManager<IdentityUser> users, SilpoOAuth oauth, SilpoTokenStore tokens) =>
        {
            var user = (await users.GetUserAsync(context.User))!;
            // The plan, saved recipes and search words go with the account row; Silpo access is revoked first.
            if (useStub)
            {
                tokens.SetStubConnected(user.Id, false);
            }
            else
            {
                await oauth.DisconnectAsync(user.Id, context.RequestAborted);
            }

            var result = await users.DeleteAsync(user);
            return result.Succeeded ? Results.NoContent() : Results.Problem();
        });

        signedIn.MapGet("/plan", async (HttpContext context, UserStore store, IRecipeProvider recipes) =>
            new { RecipeIds = (await PlannedAsync(context, store, recipes)).Select(recipe => recipe.Id) });

        signedIn.MapPut("/plan/{recipeId}", async (string recipeId, HttpContext context, UserStore store, IRecipeProvider recipes) =>
        {
            if ((await recipes.GetRecipesAsync()).All(recipe => recipe.Id != recipeId))
            {
                return Results.NotFound();
            }

            await store.AddToPlanAsync(UserId(context), recipeId);
            return Results.NoContent();
        });

        signedIn.MapDelete("/plan/{recipeId}", async (string recipeId, HttpContext context, UserStore store, IRecipeProvider recipes, ILogger<UserStore> logger) =>
        {
            await store.RemoveFromPlanAsync(UserId(context), recipeId);
            await store.ForgetStaleTicksAsync(UserId(context), recipes, logger);
            return Results.NoContent();
        });

        signedIn.MapGet("/saved", async (HttpContext context, UserStore store, IRecipeProvider recipes) =>
        {
            var saved = (await store.GetSavedAsync(UserId(context))).ToHashSet();
            return new { RecipeIds = (await recipes.GetRecipesAsync()).Where(recipe => saved.Contains(recipe.Id)).Select(recipe => recipe.Id) };
        });

        signedIn.MapPut("/saved/{recipeId}", async (string recipeId, HttpContext context, UserStore store, IRecipeProvider recipes) =>
        {
            if ((await recipes.GetRecipesAsync()).All(recipe => recipe.Id != recipeId))
            {
                return Results.NotFound();
            }

            await store.SaveRecipeAsync(UserId(context), recipeId);
            return Results.NoContent();
        });

        signedIn.MapDelete("/saved/{recipeId}", async (string recipeId, HttpContext context, UserStore store) =>
        {
            await store.RemoveSavedAsync(UserId(context), recipeId);
            return Results.NoContent();
        });

        signedIn.MapGet("/calendar", async (string? from, string? to, HttpContext context, UserStore store, IRecipeProvider recipes) =>
        {
            if (!TryDate(from, out var first) || !TryDate(to, out var last) || first > last || last.DayNumber - first.DayNumber >= 31)
            {
                return Invalid("InvalidRange", "from and to must be dates (yyyy-MM-dd), from not after to, at most 31 days.");
            }

            var known = (await recipes.GetRecipesAsync()).Select(recipe => recipe.Id).ToHashSet();
            var entries = await store.GetCalendarAsync(UserId(context), first, last);
            return Results.Ok(new { Entries = entries.Where(entry => known.Contains(entry.RecipeId)).Select(EntryView) });
        });

        signedIn.MapPut("/calendar/{date}/{meal}/{recipeId}", async (string date, string meal, string recipeId, ServingsRequest body,
            HttpContext context, UserStore store, IRecipeProvider recipes) =>
        {
            if (ParseMeal(meal) is not { } parsed || (await recipes.GetRecipesAsync()).All(recipe => recipe.Id != recipeId))
            {
                return Results.NotFound();
            }

            if (!TryDate(date, out var day))
            {
                return InvalidDate();
            }

            if (body.Servings is < 1 or > 20)
            {
                return Invalid("InvalidServings", "servings must be from 1 to 20.");
            }

            await store.SetCalendarEntryAsync(UserId(context), day, parsed, recipeId, body.Servings);
            return Results.NoContent();
        });

        signedIn.MapPost("/calendar/{date}/{meal}/{recipeId}/move", async (string date, string meal, string recipeId, MoveRequest body,
            HttpContext context, UserStore store, IRecipeProvider recipes, ILogger<UserStore> logger) =>
        {
            if (ParseMeal(meal) is not { } from || ParseMeal(body.Meal) is not { } to)
            {
                return Results.NotFound();
            }

            if (!TryDate(date, out var day) || !TryDate(body.Date, out var newDay))
            {
                return InvalidDate();
            }

            var result = await store.MoveCalendarEntryAsync(UserId(context), day, from, recipeId, newDay, to);
            if (result == CalendarMove.Moved)
            {
                await store.ForgetStaleTicksAsync(UserId(context), recipes, logger);
            }

            return result switch
            {
                CalendarMove.Moved => Results.NoContent(),
                CalendarMove.Missing => Results.NotFound(),
                _ => Invalid("Occupied", "the meal already has this dish.", StatusCodes.Status409Conflict)
            };
        });

        signedIn.MapPost("/calendar/weeks/{date}/move", async (string date, WeekMoveRequest body,
            HttpContext context, UserStore store, IRecipeProvider recipes, ILogger<UserStore> logger) =>
        {
            // The last week has no seven days left in the calendar type.
            var max = DateOnly.MaxValue.AddDays(-7);
            if (!TryDate(date, out var day) || !TryDate(body.Date, out var newDay) || day > max || newDay > max)
            {
                return InvalidDate();
            }

            if (UserStore.Monday(day) == UserStore.Monday(newDay))
            {
                return Invalid("SameWeek", "the new date must be in another week.");
            }

            var result = await store.MoveCalendarWeekAsync(UserId(context), day, newDay);
            if (result.Moved.Count == 0)
            {
                return result.Stayed.Count == 0
                    ? Results.NotFound()
                    : Invalid("Occupied", "every dish is already in that week.", StatusCodes.Status409Conflict);
            }

            await store.ForgetStaleTicksAsync(UserId(context), recipes, logger);
            var known = (await recipes.GetRecipesAsync()).Select(recipe => recipe.Id).ToHashSet();
            return Results.Ok(new
            {
                Moved = result.Moved.Where(entry => known.Contains(entry.RecipeId)).Select(EntryView),
                Stayed = result.Stayed.Where(entry => known.Contains(entry.RecipeId)).Select(EntryView)
            });
        });

        signedIn.MapDelete("/calendar/{date}/{meal}/{recipeId}", async (string date, string meal, string recipeId, HttpContext context, UserStore store,
            IRecipeProvider recipes, ILogger<UserStore> logger) =>
        {
            if (ParseMeal(meal) is not { } parsed)
            {
                return Results.NotFound();
            }

            if (!TryDate(date, out var day))
            {
                return InvalidDate();
            }

            await store.RemoveCalendarEntryAsync(UserId(context), day, parsed, recipeId);
            await store.ForgetStaleTicksAsync(UserId(context), recipes, logger);
            return Results.NoContent();
        });

        signedIn.MapGet("/list-days", async (HttpContext context, UserStore store) =>
            new { Dates = await store.GetListDaysAsync(UserId(context)) });

        signedIn.MapPut("/list-days/{date}", async (string date, HttpContext context, UserStore store, IRecipeProvider recipes) =>
        {
            if (!TryDate(date, out var day))
            {
                return InvalidDate();
            }

            var known = (await recipes.GetRecipesAsync()).Select(recipe => recipe.Id).ToHashSet();
            if ((await store.GetCalendarAsync(UserId(context), day, day)).All(entry => !known.Contains(entry.RecipeId))
                || !await store.AddListDayAsync(UserId(context), day))
            {
                return Invalid("EmptyDay", "the day has no dishes.", StatusCodes.Status409Conflict);
            }

            return Results.NoContent();
        });

        signedIn.MapDelete("/list-days/{date}", async (string date, HttpContext context, UserStore store, IRecipeProvider recipes, ILogger<UserStore> logger) =>
        {
            if (!TryDate(date, out var day))
            {
                return InvalidDate();
            }

            await store.RemoveListDayAsync(UserId(context), day);
            await store.ForgetStaleTicksAsync(UserId(context), recipes, logger);
            return Results.NoContent();
        });

        signedIn.MapGet("/shopping-list", async (HttpContext context, UserStore store, IRecipeProvider recipes, ShoppingListGenerator generator) =>
            new
            {
                Items = generator.GenerateShoppingList((await store.GetToBuyAsync(UserId(context))).Of(await recipes.GetRecipesAsync()))
                    .Select(item => new { item.Name, item.Quantity, item.Unit })
            });
    }

    private sealed record ServingsRequest(int Servings);

    private sealed record MoveRequest(string? Date, string? Meal);

    private sealed record WeekMoveRequest(string? Date);

    private static object EntryView(CalendarEntry entry) =>
        new { entry.Date, Meal = entry.Meal.ToString().ToLowerInvariant(), entry.RecipeId, entry.Servings };

    private static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    // Not Enum.TryParse: it also takes numbers.
    private static Meal? ParseMeal(string? value) => value switch
    {
        "breakfast" => Meal.Breakfast,
        "lunch" => Meal.Lunch,
        "dinner" => Meal.Dinner,
        _ => null
    };

    private static IResult Invalid(string code, string message, int? status = null) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [code] = [message] }, statusCode: status);

    private static IResult InvalidDate() => Invalid("InvalidDate", "date must be yyyy-MM-dd.");

    private static string UserId(HttpContext context) => SilpoSignInEndpoints.UserId(context.User)!;

    // A recipe can leave the dataset; its plan entry is then ignored.
    private static async Task<List<Domain.Models.Recipe>> PlannedAsync(HttpContext context, UserStore store, IRecipeProvider recipes)
    {
        var plan = (await store.GetPlanAsync(UserId(context))).ToHashSet();
        return (await recipes.GetRecipesAsync()).Where(recipe => plan.Contains(recipe.Id)).ToList();
    }
}
