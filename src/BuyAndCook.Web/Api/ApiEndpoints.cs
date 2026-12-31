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

        api.MapGet("/recipes", async (HttpContext context, RecipeLibrary library, UserManager<IdentityUser> users,
            SignInManager<IdentityUser> signIn) =>
        {
            NeverStored(context);
            var (user, rejected) = await VisitorAsync(context, users, signIn);
            return rejected
                ? Results.Unauthorized()
                : Results.Ok((await library.GetAsync(user?.Id))
                    .Select(recipe => new { recipe.Id, recipe.Name, recipe.ImageUrl, IngredientCount = recipe.Ingredients.Count, recipe.IsOwn }));
        });

        api.MapGet("/recipes/{id}", async (string id, HttpContext context, IRecipeProvider recipes, UserStore store, UserManager<IdentityUser> users,
            SignInManager<IdentityUser> signIn) =>
        {
            NeverStored(context);
            // Who asks comes first: an own recipe is there for its owner only.
            var (user, rejected) = await VisitorAsync(context, users, signIn);
            if (rejected)
            {
                return Results.Unauthorized();
            }

            var recipe = !OwnRecipe.IsOwnId(id) ? (await recipes.GetRecipesAsync()).FirstOrDefault(found => found.Id == id)
                : user != null ? await store.GetOwnRecipeAsync(user.Id, id)
                : null;
            if (recipe == null)
            {
                return Results.NotFound();
            }

            // Guests get no cooking steps. A copy: the recipe itself is shared by all requests.
            return Results.Ok(user != null ? recipe : new Domain.Models.Recipe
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

        signedIn.MapPost("/own-recipes", async (OwnRecipeDraft body, HttpContext context, UserStore store) =>
        {
            var added = await store.AddOwnRecipeAsync(UserId(context), body, body.SubmissionId);
            return added.Error is { } error
                ? Invalid(error.ToString(), Explain(error), error == OwnRecipeError.TooManyRecipes ? StatusCodes.Status409Conflict : null)
                : Results.Created($"/api/recipes/{added.Id}", new { added.Id });
        });

        signedIn.MapPut("/own-recipes/{id}", async (string id, OwnRecipeDraft body, HttpContext context, UserStore store,
            RecipeLibrary library, ILogger<UserStore> logger) =>
        {
            var updated = await store.UpdateOwnRecipeAsync(UserId(context), id, body, body.Version ?? "");
            switch (updated.Outcome)
            {
                case OwnRecipeUpdate.Saved:
                    await store.ForgetStaleTicksAsync(UserId(context), library, logger);
                    return Results.NoContent();
                case OwnRecipeUpdate.NotFound:
                    return Results.NotFound();
                case OwnRecipeUpdate.ChangedMeanwhile:
                    return Invalid(nameof(OwnRecipeUpdate.ChangedMeanwhile), "the recipe was changed meanwhile.", StatusCodes.Status409Conflict);
                default:
                    return Invalid(updated.Error!.Value.ToString(), Explain(updated.Error.Value));
            }
        });

        signedIn.MapDelete("/own-recipes/{id}", async (string id, HttpContext context, UserStore store, RecipeLibrary library, ILogger<UserStore> logger) =>
        {
            if (await store.DeleteOwnRecipeAsync(UserId(context), id, await CatalogueIdsAsync(library, logger)))
            {
                await store.ForgetStaleTicksAsync(UserId(context), library, logger);
            }

            return Results.NoContent();
        });

        signedIn.MapGet("/plan", async (HttpContext context, UserStore store, RecipeLibrary library) =>
            new { RecipeIds = (await PlannedAsync(context, store, library)).Select(recipe => recipe.Id) });

        signedIn.MapPut("/plan/{recipeId}", async (string recipeId, HttpContext context, UserStore store, RecipeLibrary library) =>
        {
            if (!await KnownAsync(context, library, recipeId))
            {
                return Results.NotFound();
            }

            return await store.AddToPlanAsync(UserId(context), recipeId) ? Results.NoContent() : Results.NotFound();
        });

        signedIn.MapDelete("/plan/{recipeId}", async (string recipeId, HttpContext context, UserStore store, RecipeLibrary library, ILogger<UserStore> logger) =>
        {
            await store.RemoveFromPlanAsync(UserId(context), recipeId);
            await store.ForgetStaleTicksAsync(UserId(context), library, logger);
            return Results.NoContent();
        });

        signedIn.MapGet("/saved", async (HttpContext context, UserStore store, RecipeLibrary library) =>
        {
            var saved = (await store.GetSavedAsync(UserId(context))).ToHashSet();
            return new { RecipeIds = (await library.GetAsync(UserId(context))).Where(recipe => saved.Contains(recipe.Id)).Select(recipe => recipe.Id) };
        });

        signedIn.MapPut("/saved/{recipeId}", async (string recipeId, HttpContext context, UserStore store, RecipeLibrary library) =>
        {
            if (!await KnownAsync(context, library, recipeId))
            {
                return Results.NotFound();
            }

            return await store.SaveRecipeAsync(UserId(context), recipeId) ? Results.NoContent() : Results.NotFound();
        });

        signedIn.MapDelete("/saved/{recipeId}", async (string recipeId, HttpContext context, UserStore store) =>
        {
            await store.RemoveSavedAsync(UserId(context), recipeId);
            return Results.NoContent();
        });

        signedIn.MapGet("/calendar", async (string? from, string? to, HttpContext context, UserStore store, RecipeLibrary library) =>
        {
            if (!TryDate(from, out var first) || !TryDate(to, out var last) || first > last || last.DayNumber - first.DayNumber >= 31)
            {
                return Invalid("InvalidRange", "from and to must be dates (yyyy-MM-dd), from not after to, at most 31 days.");
            }

            var known = (await library.GetAsync(UserId(context))).Select(recipe => recipe.Id).ToHashSet();
            var entries = await store.GetCalendarAsync(UserId(context), first, last);
            return Results.Ok(new { Entries = entries.Where(entry => known.Contains(entry.RecipeId)).Select(EntryView) });
        });

        signedIn.MapPut("/calendar/{date}/{meal}/{recipeId}", async (string date, string meal, string recipeId, ServingsRequest body,
            HttpContext context, UserStore store, RecipeLibrary library, ILogger<UserStore> logger) =>
        {
            if (ParseMeal(meal) is not { } parsed || !await KnownAsync(context, library, recipeId))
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

            return await store.SetCalendarEntryAsync(UserId(context), day, parsed, recipeId, body.Servings,
                await CatalogueIdsAsync(library, logger))
                ? Results.NoContent()
                : Results.NotFound();
        });

        signedIn.MapPost("/calendar/{date}/{meal}/{recipeId}/move", async (string date, string meal, string recipeId, MoveRequest body,
            HttpContext context, UserStore store, RecipeLibrary library, ILogger<UserStore> logger) =>
        {
            if (ParseMeal(meal) is not { } from || ParseMeal(body.Meal) is not { } to)
            {
                return Results.NotFound();
            }

            if (!TryDate(date, out var day) || !TryDate(body.Date, out var newDay))
            {
                return InvalidDate();
            }

            var result = await store.MoveCalendarEntryAsync(UserId(context), day, from, recipeId, newDay, to,
                await CatalogueIdsAsync(library, logger));
            if (result == CalendarMove.Moved)
            {
                await store.ForgetStaleTicksAsync(UserId(context), library, logger);
            }

            return result switch
            {
                CalendarMove.Moved => Results.NoContent(),
                CalendarMove.Missing => Results.NotFound(),
                _ => Invalid("Occupied", "the meal already has this dish.", StatusCodes.Status409Conflict)
            };
        });

        signedIn.MapPost("/calendar/weeks/{date}/move", async (string date, WeekMoveRequest body,
            HttpContext context, UserStore store, RecipeLibrary library, ILogger<UserStore> logger) =>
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

            // Read before the write: a move must not be stored and then answered with a failure.
            var known = (await library.GetAsync(UserId(context))).Select(recipe => recipe.Id).ToHashSet();
            var result = await store.MoveCalendarWeekAsync(UserId(context), day, newDay, await CatalogueIdsAsync(library, logger));
            if (result.Moved.Count == 0)
            {
                return result.Stayed.Count == 0
                    ? Results.NotFound()
                    : Invalid("Occupied", "every dish is already in that week.", StatusCodes.Status409Conflict);
            }

            await store.ForgetStaleTicksAsync(UserId(context), library, logger);
            return Results.Ok(new
            {
                Moved = result.Moved.Where(entry => known.Contains(entry.RecipeId)).Select(EntryView),
                Stayed = result.Stayed.Where(entry => known.Contains(entry.RecipeId)).Select(EntryView)
            });
        });

        signedIn.MapDelete("/calendar/{date}/{meal}/{recipeId}", async (string date, string meal, string recipeId, HttpContext context, UserStore store,
            RecipeLibrary library, ILogger<UserStore> logger) =>
        {
            if (ParseMeal(meal) is not { } parsed)
            {
                return Results.NotFound();
            }

            if (!TryDate(date, out var day))
            {
                return InvalidDate();
            }

            await store.RemoveCalendarEntryAsync(UserId(context), day, parsed, recipeId, await CatalogueIdsAsync(library, logger));
            await store.ForgetStaleTicksAsync(UserId(context), library, logger);
            return Results.NoContent();
        });

        // Only the days with a dish of a known recipe: the others show nothing to buy.
        signedIn.MapGet("/list-days", async (HttpContext context, UserStore store, RecipeLibrary library) =>
        {
            var known = (await library.GetAsync(UserId(context))).Select(recipe => recipe.Id).ToHashSet();
            var listed = (await store.GetToBuyAsync(UserId(context))).Days;
            return new { Dates = listed.Where(entry => known.Contains(entry.RecipeId)).Select(entry => entry.Date).Distinct() };
        });

        signedIn.MapPut("/list-days/{date}", async (string date, HttpContext context, UserStore store, RecipeLibrary library) =>
        {
            if (!TryDate(date, out var day))
            {
                return InvalidDate();
            }

            // Not CatalogueIdsAsync: without the catalogue the day is not listed at all.
            var catalogue = (await library.GetAsync(null)).Select(recipe => recipe.Id).ToList();
            if (!await store.AddListDayAsync(UserId(context), day, catalogue))
            {
                return Invalid("EmptyDay", "the day has no dishes.", StatusCodes.Status409Conflict);
            }

            return Results.NoContent();
        });

        signedIn.MapDelete("/list-days/{date}", async (string date, HttpContext context, UserStore store, RecipeLibrary library, ILogger<UserStore> logger) =>
        {
            if (!TryDate(date, out var day))
            {
                return InvalidDate();
            }

            await store.RemoveListDayAsync(UserId(context), day);
            await store.ForgetStaleTicksAsync(UserId(context), library, logger);
            return Results.NoContent();
        });

        signedIn.MapGet("/shopping-list", async (HttpContext context, UserStore store, RecipeLibrary library, ShoppingListGenerator generator) =>
            new
            {
                Items = generator.GenerateShoppingList((await store.GetToBuyAsync(UserId(context))).Dishes(await library.GetAsync(UserId(context))))
                    .Select(item => new { item.Name, item.Quantity, item.Unit })
            });
    }

    // The signed-in person of a public route, if any. Rejected: a token that must not pass as a guest.
    private static async Task<(IdentityUser? User, bool Rejected)> VisitorAsync(HttpContext context, UserManager<IdentityUser> users,
        SignInManager<IdentityUser> signIn)
    {
        // Under /api the default scheme reads only the bearer token, so the website cookie is asked for by name.
        if (context.Request.Headers.Authorization.Count > 0)
        {
            // Even beside a cookie: the app refreshes on 401. A bearer token outlives a deleted account or a password
            // reset by up to an hour.
            var bearer = await signIn.ValidateSecurityStampAsync(context.User);
            return (bearer, bearer == null);
        }

        // The cookie of a deleted account still authenticates for a while: such a visitor is a guest.
        var cookie = (await context.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Principal;
        return (cookie != null ? await users.GetUserAsync(cookie) : null, false);
    }

    // Own recipes are read only for an own id: adding a catalogue recipe works when they cannot be read.
    private static async Task<bool> KnownAsync(HttpContext context, RecipeLibrary library, string recipeId) =>
        (await library.GetAsync(OwnRecipe.IsOwnId(recipeId) ? UserId(context) : null)).Any(recipe => recipe.Id == recipeId);

    // For the writes that clean up list days; null, every dish counts, when the catalogue cannot be read.
    private static async Task<IReadOnlyCollection<string>?> CatalogueIdsAsync(RecipeLibrary library, ILogger logger)
    {
        try
        {
            return (await library.GetAsync(null)).Select(recipe => recipe.Id).ToList();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Catalogue loading failed");
            return null;
        }
    }

    // The same address answers each person differently: no cache may keep an answer.
    private static void NeverStored(HttpContext context) => context.Response.Headers.CacheControl = "no-store";

    private static string Explain(OwnRecipeError error) => error switch
    {
        OwnRecipeError.TooManyRecipes => $"at most {UserStore.MaxOwnRecipes} own recipes.",
        OwnRecipeError.InvalidName => $"name is required, at most {UserStore.MaxNameLength} characters.",
        OwnRecipeError.InvalidSourceUrl => "sourceUrl must be an http or https address.",
        OwnRecipeError.InvalidServings => "servings must be from 1 to 100.",
        OwnRecipeError.InvalidTotalMinutes => "totalMinutes must be from 1 to 10080.",
        OwnRecipeError.TooManyIngredients => $"at most {UserStore.MaxIngredients} ingredients.",
        OwnRecipeError.InvalidIngredient => $"an ingredient needs a name of at most {UserStore.MaxNameLength} characters, a unit of at most {UserStore.MaxUnitLength} and a quantity from 0 to {UserStore.MaxQuantity}.",
        OwnRecipeError.TooManySteps => $"at most {UserStore.MaxSteps} steps.",
        OwnRecipeError.StepTooLong => $"a step has at most {UserStore.MaxStepLength} characters.",
        _ => $"the recipe has at most {UserStore.MaxOwnRecipeBytes / 1024} KB."
    };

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
    private static async Task<List<Domain.Models.Recipe>> PlannedAsync(HttpContext context, UserStore store, RecipeLibrary library)
    {
        var plan = (await store.GetPlanAsync(UserId(context))).ToHashSet();
        return (await library.GetAsync(UserId(context))).Where(recipe => plan.Contains(recipe.Id)).ToList();
    }
}
