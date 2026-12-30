using System.Text.Json;
using BuyAndCook.Web.Components;
using BuyAndCook.Web.Data;
using Microsoft.AspNetCore.Identity;

namespace BuyAndCook.Web.Tests;

public sealed class RecipeFormTests
{
    [Theory]
    [InlineData("", 0d)]
    [InlineData("  ", 0d)]
    [InlineData("2", 2d)]
    [InlineData("1,5", 1.5)]
    [InlineData("1.5", 1.5)]
    [InlineData("1/2", 0.5)]
    [InlineData("½", 0.5)]
    [InlineData("1½", 1.5)]
    [InlineData("1 ½", 1.5)]
    [InlineData("2 1/4", 2.25)]
    [InlineData("1/3", 0.333)]
    [InlineData("1/0", null)]
    [InlineData("-1", null)]
    [InlineData("1,", null)]
    [InlineData("1 000", null)]
    [InlineData("2-3", null)]
    [InlineData("пів", null)]
    [InlineData("NaN", null)]
    public void Amounts_are_read(string text, double? amount) => Assert.Equal(amount, RecipeFormModel.ParseAmount(text));

    [Fact]
    public void A_filled_form_becomes_a_draft()
    {
        var model = new RecipeFormModel { Name = "Суп", Servings = "4", Hours = "1", Minutes = "30", SourceUrl = " https://example.com " };
        model.Ingredients[0].Name = "Олія";
        model.AddRow().Name = "Морква";
        model.Ingredients[1].Amount = "½";
        var other = model.AddRow();
        (other.Name, other.Amount, other.Unit, other.Other) = ("Зелень", "2", RecipeFormModel.OtherUnit, "в'язка");
        model.AddRow(); // left empty
        model.Steps[0].Text = "Звари.";
        model.AddStep();

        var (draft, errors) = model.Check();

        Assert.Empty(errors);
        Assert.Equal([("Олія", 0, "за смаком"), ("Морква", 0.5, "шт"), ("Зелень", 2, "в'язка")],
            draft!.Ingredients!.Select(item => (item!.Name, item.Quantity, item.Unit)));
        Assert.Equal(["Звари."], draft.Steps);
        Assert.Equal((4, 90), (draft.Servings, draft.TotalMinutes));
        Assert.Equal("https://example.com", draft.SourceUrl);
    }

    [Fact]
    public void Every_bad_field_has_its_own_error_in_the_order_of_the_form()
    {
        var model = new RecipeFormModel { Servings = "0", Minutes = "багато", SourceUrl = "example.com", Paste = "щось" };
        var row = model.Ingredients[0];
        (row.Name, row.Amount, row.Unit, row.Other) = (new string('а', 201), "трохи", RecipeFormModel.OtherUnit, new string('б', 51));
        var nameless = model.AddRow();
        (nameless.Amount, nameless.Unit) = ("2000000", "г");
        var tasted = model.AddRow();
        (tasted.Name, tasted.Amount, tasted.Unit) = ("Сіль", "1", "за смаком");
        model.Steps[0].Text = new string('в', 2001);
        for (var i = 0; i < 60; i++)
        {
            model.AddStep().Text = "крок";
        }

        var (draft, errors) = model.Check();

        Assert.Null(draft);
        Assert.Equal(["name", "ing-1-name", "ing-1-amount", "ing-1-unit", $"ing-{nameless.Id}-name", $"ing-{nameless.Id}-amount",
            $"ing-{tasted.Id}-amount", "paste", "step-2", "steps", "servings", "time", "source"], errors.Select(error => error.Key));
    }

    [Fact]
    public void Each_line_of_a_step_is_a_step()
    {
        var model = new RecipeFormModel { Name = "Суп" };
        model.Steps[0].Text = "Наріж.\r\n\n Звари. \nПодай.";

        Assert.Equal(["Наріж.", "Звари.", "Подай."], model.Check().Draft!.Steps);
    }

    [Fact]
    public void The_limits_of_steps_apply_to_the_lines()
    {
        var model = new RecipeFormModel { Name = "Суп" };
        model.Steps[0].Text = new string('а', 1500) + "\n" + new string('б', 1500);
        Assert.Empty(model.Check().Errors);

        model.Steps[0].Text = "крок\n" + new string('а', 2001);
        Assert.Equal("step-2", Assert.Single(model.Check().Errors).Key);

        model.Steps[0].Text = string.Join("\n", Enumerable.Repeat("крок", 61));
        Assert.Equal("steps", Assert.Single(model.Check().Errors).Key);
    }

    [Theory]
    [InlineData("0,0004")]
    [InlineData("1/5000")]
    public void An_amount_too_small_to_keep_is_an_error(string amount)
    {
        var model = new RecipeFormModel { Name = "Суп" };
        (model.Ingredients[0].Name, model.Ingredients[0].Amount, model.Ingredients[0].Unit) = ("Шафран", amount, "кг");

        var (key, text) = Assert.Single(model.Check().Errors);

        Assert.Equal("ing-1-amount", key);
        Assert.Contains("меншу одиницю", text);
    }

    [Fact]
    public void Another_unit_must_be_written()
    {
        var model = new RecipeFormModel { Name = "Суп" };
        (model.Ingredients[0].Name, model.Ingredients[0].Amount, model.Ingredients[0].Unit) = ("Кріп", "1", RecipeFormModel.OtherUnit);

        Assert.Equal("ing-1-unit", Assert.Single(model.Check().Errors).Key);
    }

    [Fact]
    public void A_unit_without_an_amount_is_to_taste()
    {
        var model = new RecipeFormModel { Name = "Суп" };
        (model.Ingredients[0].Name, model.Ingredients[0].Unit) = ("Борошно", "г");

        Assert.Equal("за смаком", model.Check().Draft!.Ingredients!.Single()!.Unit);
    }

    [Fact]
    public void Every_limit_of_the_store_has_its_own_words()
    {
        var texts = Enum.GetValues<OwnRecipeError>().Select(RecipeFormModel.Explain).ToList();

        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.All(texts, text => Assert.Matches("[а-яіїєґ]", text));
        Assert.Equal("source", RecipeFormModel.FieldOf(OwnRecipeError.InvalidSourceUrl));
        Assert.Null(RecipeFormModel.FieldOf(OwnRecipeError.TooManyRecipes));
    }

    // What the API accepts and the form could not have typed: none of it may change by opening and saving.
    [Fact]
    public async Task A_stored_recipe_opened_and_saved_unchanged_stays_the_same()
    {
        using var database = new TestDatabase();
        var store = new UserStore(database);
        await using (var db = database.CreateDbContext())
        {
            db.Users.Add(new IdentityUser("a") { Id = "a" });
            await db.SaveChangesAsync();
        }

        var draft = new OwnRecipeDraft("Суп",
            [new("Олія", 1.0 / 3, "ст. л."), new("Сіль", 0, "г"), new("Яйце", 2, ""), new("Перець", 0, ""),
             new("Кріп", 0, RecipeFormModel.ToTaste), new("Цукор", 1.5, RecipeFormModel.ToTaste), new("Дріжджі", 0.00001, "кг"),
             new("Мука", 1000000, "жменя"), new("Вода", 2.25, "інша"), new("Сода", 0.5, "ч. л.")],
            [new string('я', 2000), "Подай."], "https://example.com/a?b=c", "Галя", 4, 10080);
        var id = (await store.AddOwnRecipeAsync("a", draft)).Id!;
        var stored = (await store.GetOwnRecipeAsync("a", id))!;

        var model = RecipeFormModel.Of(stored);
        Assert.Equal(("168", ""), (model.Hours, model.Minutes));
        Assert.Equal(RecipeFormModel.OtherUnit, model.Ingredients[7].Unit);
        Assert.Equal("жменя", model.Ingredients[7].Other);
        // Through the browser's storage too.
        var kept = JsonSerializer.Deserialize<RecipeFormModel>(JsonSerializer.Serialize(model))!;
        var (again, errors) = kept.Check();

        Assert.Empty(errors);
        Assert.Equal(stored.Version, kept.Version);
        Assert.Equal(OwnRecipeUpdate.Saved, (await store.UpdateOwnRecipeAsync("a", id, again!, "another")).Outcome);
        Assert.Equal(stored.Version, (await store.GetOwnRecipeAsync("a", id))!.Version);
    }

    [Fact]
    public void An_edited_amount_or_unit_replaces_the_stored_one()
    {
        var model = RecipeFormModel.Of(new VersionedRecipe
        {
            Name = "Суп", Version = "v", Ingredients = [new("Сіль", 0, "г"), new("Олія", 1.23456, "л")]
        });
        model.Ingredients[0].Unit = "кг";
        model.Ingredients[1].Amount = "2";

        Assert.Equal([(0d, "за смаком"), (2d, "л")], model.Check().Draft!.Ingredients!.Select(item => (item!.Quantity, item.Unit)));
    }

    [Fact]
    public void Pasted_lines_become_rows_and_none_is_dropped()
    {
        var model = new RecipeFormModel { Paste = "Олія - 2 ст. л.\r\n\n1,5 кг картоплі\nжменя чогось\n" };

        Assert.True(model.AddPasted());

        Assert.Equal([("Олія", "2", "ст. л.", false), ("Картоплі", "1,5", "кг", false), ("жменя чогось", "", "", true)],
            model.Ingredients.Select(row => (row.Name, row.Amount, row.Unit, row.Unrecognised)));
        Assert.Equal("", model.Paste);
    }

    [Fact]
    public void More_lines_than_a_recipe_holds_stay_in_the_field()
    {
        var paste = string.Join("\n", Enumerable.Repeat("сіль", 101));
        var model = new RecipeFormModel { Paste = paste };

        Assert.False(model.AddPasted());
        Assert.Equal(paste, model.Paste);
        Assert.Single(model.Ingredients);
    }
}
