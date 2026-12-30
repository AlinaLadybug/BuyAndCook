using BuyAndCook.Web.Components;
using BuyAndCook.Web.Data;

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
    public void Every_limit_of_the_store_has_its_own_words()
    {
        var texts = Enum.GetValues<OwnRecipeError>().Select(RecipeFormModel.Explain).ToList();

        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.All(texts, text => Assert.Matches("[а-яіїєґ]", text));
        Assert.Equal("source", RecipeFormModel.FieldOf(OwnRecipeError.InvalidSourceUrl));
        Assert.Null(RecipeFormModel.FieldOf(OwnRecipeError.TooManyRecipes));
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
