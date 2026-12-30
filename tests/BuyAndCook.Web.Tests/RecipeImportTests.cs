using BuyAndCook.Web.Components;
using BuyAndCook.Web.Import;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace BuyAndCook.Web.Tests;

public sealed class RecipeImportTests
{
    [Fact]
    public void A_page_fills_the_form_as_a_new_recipe()
    {
        var model = new RecipeFormModel { Name = "Набране", Paste = "щось", Servings = "9", Link = "https://recipes.example/old" };
        var submission = model.SubmissionId;
        var recipe = new RecipeDraft("Борщ", "Кухар", ["2 ст. л. олії", "трохи зелені на око 2"], ["Наріж.", "Звари."], 4, 90, RecipeCut.Unread);

        model.Fill(recipe, new Uri("https://recipes.example/borshch"));

        Assert.NotEqual(submission, model.SubmissionId);
        Assert.Equal(("Борщ", "Кухар", "4", "1", "30", ""), (model.Name, model.Author, model.Servings, model.Hours, model.Minutes, model.Paste));
        Assert.Equal("https://recipes.example/borshch", model.SourceUrl);
        Assert.Equal("https://recipes.example/old", model.Link);
        Assert.Equal([("Олії", "2", "ст. л.", false), ("трохи зелені на око 2", "", "", true)],
            model.Ingredients.Select(row => (row.Name, row.Amount, row.Unit, row.Unrecognised)));
        Assert.Equal(["Наріж.", "Звари."], model.Steps.Select(step => step.Text));
        Assert.Equal(RecipeCut.Unread, model.Imported);
        Assert.Equal("recipes.example", model.ImportedFrom);
    }

    [Theory]
    [InlineData(null, "", "")]
    [InlineData(45, "", "45")]
    [InlineData(120, "2", "")]
    public void Time_and_what_the_page_does_not_say_are_left_empty(int? total, string hours, string minutes)
    {
        var model = new RecipeFormModel();

        model.Fill(new RecipeDraft("Суп", null, ["Сіль"], [], null, total, RecipeCut.None), new Uri("https://recipes.example/s"));

        Assert.Equal((hours, minutes, "", ""), (model.Hours, model.Minutes, model.Servings, model.Author));
        Assert.Equal("", Assert.Single(model.Steps).Text);
    }

    [Theory]
    [InlineData("\"recipeYield\":\"12 штук\"", RecipeCut.ServingsUnread)]
    [InlineData("\"recipeYield\":[\"Serves 4\",\"12 pieces\"]", RecipeCut.ServingsUnread)]
    [InlineData("\"totalTime\":\"1 година\"", RecipeCut.TimeUnread)]
    [InlineData("\"prepTime\":\"PT20M\",\"cookTime\":\"довго\"", RecipeCut.TimeUnread)]
    [InlineData("\"totalTime\":\"PT0M\"", RecipeCut.None)]
    [InlineData("\"totalTime\":\"PT999999999999999999999M\"", RecipeCut.TimeUnread)]
    [InlineData("\"author\":{\"@id\":\"#cook\"}", RecipeCut.AuthorUnread)]
    [InlineData("\"recipeYield\":\"\",\"totalTime\":null,\"author\":[]", RecipeCut.None)]
    public void What_a_page_states_and_cannot_be_read_is_recorded(string properties, RecipeCut cut)
    {
        var recipe = Read(properties);

        Assert.Equal(cut, recipe.Cut);
        Assert.Equal((null, null, null), (recipe.Servings, recipe.TotalMinutes, recipe.Author));
    }

    [Theory]
    [InlineData("Serves 4", 4)]
    [InlineData("4 servings", 4)]
    [InlineData("serves 4-6", 6)]
    public void English_servings_are_read(string text, int servings)
    {
        var recipe = Read($"\"recipeYield\":\"{text}\"");

        Assert.Equal((servings, RecipeCut.None), (recipe.Servings, recipe.Cut));
    }

    private static RecipeDraft Read(string properties) => RecipeJsonLd.Parse(
        "<script type=\"application/ld+json\">{\"@type\":\"Recipe\",\"name\":\"Суп\",\"recipeIngredient\":[\"Сіль\"],"
        + properties + "}</script>")!;

    [Fact]
    public void Every_cut_and_every_refusal_has_its_own_words()
    {
        var cuts = Enum.GetValues<RecipeCut>().Where(cut => cut != RecipeCut.None).ToList();
        Assert.All(cuts, cut => Assert.Single(RecipeFormModel.Notes(cut)));
        Assert.Equal(cuts.Count, cuts.Select(cut => RecipeFormModel.Notes(cut).Single()).Distinct().Count());
        Assert.Empty(RecipeFormModel.Notes(RecipeCut.None));

        var texts = Enum.GetValues<RecipeFetchError>().Select(RecipeFormModel.Explain).Append(RecipeFormModel.NoRecipe).ToList();
        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.All(texts, text => Assert.EndsWith("Додай рецепт вручну нижче.", text));
    }

    [Fact]
    public async Task The_invented_long_page_is_over_the_limits()
    {
        var page = await new StubRecipePageSource().FetchAsync("user", "https://recipes.example/long", default);

        var recipe = RecipeJsonLd.Parse(page.Html!)!;

        Assert.Equal(RecipeCut.Name | RecipeCut.Ingredients | RecipeCut.StepText | RecipeCut.Steps | RecipeCut.Unread, recipe.Cut);
    }

    [Theory]
    [InlineData("Development", "true", true)]
    [InlineData("Development", "false", false)]
    [InlineData("Production", "true", false)]
    [InlineData("Staging", "true", false)]
    public void Invented_pages_exist_only_in_development_behind_the_flag(string environment, string flag, bool stub)
    {
        var path = Path.Combine(Path.GetTempPath(), $"import-{Guid.NewGuid():N}.db");
        try
        {
            using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment);
                builder.UseSetting("Database:Path", path);
                builder.UseSetting("RecipeImport:UseStub", flag);
            });

            var source = app.Services.GetRequiredService<IRecipePageSource>();

            Assert.IsType(stub ? typeof(StubRecipePageSource) : typeof(RecipePageFetcher), source);
            if (!stub)
            {
                Assert.Same(app.Services.GetRequiredService<RecipePageFetcher>(), source);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
