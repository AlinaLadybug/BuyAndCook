using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuyAndCook.Web.Import;

namespace BuyAndCook.Web.Tests;

public class RecipeJsonLdTests
{
    private static string Page(string json) =>
        $"<html><head><script type=\"application/ld+json\">{json}</script></head><body></body></html>";

    private static RecipeDraft? Parse(object recipe) => RecipeJsonLd.Parse(Page(JsonSerializer.Serialize(recipe)));

    private static Dictionary<string, object> Recipe(params (string Key, object Value)[] extra)
    {
        var recipe = new Dictionary<string, object>
        {
            ["@type"] = "Recipe",
            ["name"] = "Вигадана юшка",
            ["recipeIngredient"] = new[] { "2 моркви", "сіль за смаком" }
        };
        foreach (var (key, value) in extra)
        {
            recipe[key] = value;
        }

        return recipe;
    }

    [Fact]
    public void ReadsSimpleRecipe()
    {
        var draft = Parse(Recipe(("author", "Тестовий Кухар"), ("recipeYield", 4), ("totalTime", "PT1H30M"),
            ("recipeInstructions", new[] { "Наріжте.", "Зваріть." })))!;

        Assert.Equal("Вигадана юшка", draft.Name);
        Assert.Equal("Тестовий Кухар", draft.Author);
        Assert.Equal(new[] { "2 моркви", "сіль за смаком" }, draft.Ingredients);
        Assert.Equal(new[] { "Наріжте.", "Зваріть." }, draft.Steps);
        Assert.Equal(4, draft.Servings);
        Assert.Equal(90, draft.TotalMinutes);
        Assert.Equal(RecipeCut.None, draft.Cut);
    }

    [Theory]
    [InlineData("<SCRIPT TYPE='Application/LD+JSON'>{0}</SCRIPT>")]
    [InlineData("<script id=\"a>b\" data-x='<' type=application/ld+json >{0}</script >")]
    [InlineData("<script\n  nonce=\"1\"\n  type = \"application/ld+json; charset=utf-8\"\n>\n{0}\n</script>")]
    [InlineData("<script type=\"application/ld+json\"><!--\n{0}\n--></script>")]
    [InlineData("<script type=\"application/ld+json\">//<![CDATA[\n{0}\n//]]></script>")]
    [InlineData("<script type=\"application/ld+json\">/*<![CDATA[*/{0}/*]]>*/</script>")]
    [InlineData("<script type=\"application/ld+json\">{{ broken</script><script type=\"application/ld+json\">{0}</script>")]
    [InlineData("<style>a::after{{content:'<!--'}}</style><script>var s = '<!--';</script><script type=\"application/ld+json\">{0}</script>")]
    public void FindsTheScript(string html)
    {
        var page = string.Format(html, JsonSerializer.Serialize(Recipe()));

        Assert.Equal("Вигадана юшка", RecipeJsonLd.Parse(page)?.Name);
    }

    [Theory]
    [InlineData("<!-- <script type=\"application/ld+json\">{0}</script> -->")]
    [InlineData("<div data-a='<script type=\"application/ld+json\">{0}</script>'></div>")]
    [InlineData("<script type=\"application/json\">{0}</script>")]
    public void IgnoresWhatIsNotAnLdJsonScript(string html)
    {
        Assert.Null(RecipeJsonLd.Parse(string.Format(html, JsonSerializer.Serialize(Recipe()))));
    }

    [Fact]
    public void FindsRecipeInArrayAndGraphWithTypeList()
    {
        var other = new Dictionary<string, object> { ["@type"] = "WebSite", ["name"] = "Сайт" };
        var recipe = Recipe(("@type", new[] { "NewsArticle", "Recipe" }));

        Assert.NotNull(Parse(new object[] { other, recipe }));
        Assert.NotNull(Parse(new Dictionary<string, object> { ["@graph"] = new object[] { other, recipe } }));
    }

    [Theory]
    [InlineData("""{"@type":"Recipe","recipeIngredient":["2 моркви"]}""")]
    [InlineData("""{"@type":"Recipe","name":"Юшка","recipeIngredient":[" ", "<br>"]}""")]
    [InlineData("""{"@type":"Article","name":"Юшка","recipeIngredient":["2 моркви"]}""")]
    [InlineData("""{"@type":"Recipe","name":"\ud800","recipeIngredient":["2 моркви"]}""")]
    [InlineData("\"Recipe\"")]
    [InlineData("")]
    public void ReturnsNullWithoutNameOrIngredients(string json)
    {
        Assert.Null(RecipeJsonLd.Parse(Page(json)));
    }

    [Fact]
    public void AcceptsRawLineBreaksInStrings()
    {
        var draft = RecipeJsonLd.Parse(Page("""
            {"@type":"Recipe","name":"Юшка","recipeIngredient":["2 моркви"],"recipeInstructions":"Наріжте.
            Зваріть."}
            """))!;

        Assert.Equal(new[] { "Наріжте.", "Зваріть." }, draft.Steps);
    }

    [Theory]
    [InlineData("""{"name":"Оля"}""", "Оля")]
    [InlineData("""[{"@id":"#x"},{"@type":"Person","name":"Оля"}]""", "Оля")]
    [InlineData("""["Оля","Іван"]""", "Оля")]
    [InlineData("""{"@id":"#x"}""", null)]
    [InlineData("42", null)]
    public void ReadsAuthor(string author, string? expected)
    {
        Assert.Equal(expected, Parse(Recipe(("author", JsonDocument.Parse(author).RootElement)))!.Author);
    }

    [Fact]
    public void FlattensSectionsAndSteps()
    {
        var instructions = JsonDocument.Parse("""
            [{"@type":"HowToSection","name":"Тісто","itemListElement":[
                {"@type":"HowToStep","text":"Замісіть."},
                {"@type":"HowToSection","itemListElement":{"@type":"HowToStep","name":"Охолодіть."}}]},
             {"@type":"ListItem","item":{"@type":"HowToStep","text":"Спечіть."}},
             "Подайте."]
            """).RootElement;

        Assert.Equal(new[] { "Замісіть.", "Охолодіть.", "Спечіть.", "Подайте." },
            Parse(Recipe(("recipeInstructions", instructions)))!.Steps);
    }

    [Fact]
    public void SplitsHtmlInstructionsIntoSteps()
    {
        var draft = Parse(Recipe(("recipeInstructions", "<p>Наріжте &amp; змішайте.</p><p>Печіть при t &lt; 180 &deg;C.</p>")))!;

        Assert.Equal(new[] { "Наріжте & змішайте.", "Печіть при t < 180 °C." }, draft.Steps);
    }

    [Theory]
    [InlineData("4", 4)]
    [InlineData("\"4\"", 4)]
    [InlineData("\"4-6 порцій\"", 6)]
    [InlineData("\"на 2 особи\"", 2)]
    [InlineData("\"4 servings\"", 4)]
    [InlineData("[\"6\",\"6 порцій\"]", 6)]
    [InlineData("[\"12\",\"12 штук\"]", null)]
    [InlineData("\"12 млинців\"", null)]
    [InlineData("0", null)]
    [InlineData("1e999", null)]
    [InlineData("99999999999999999999", null)]
    public void ReadsServings(string yield, int? expected)
    {
        Assert.Equal(expected, Parse(Recipe(("recipeYield", JsonDocument.Parse(yield).RootElement)))!.Servings);
    }

    [Theory]
    [InlineData("P0DT45M", null, null, 45)]
    [InlineData("P1DT2H", null, null, 1560)]
    [InlineData(null, "PT15M", "PT1H", 75)]
    [InlineData("PT0M", null, "PT20M", 20)]
    [InlineData("45 хвилин", null, null, null)]
    [InlineData("P1M", null, null, null)]
    [InlineData("PT999999999999999999999M", null, null, null)]
    [InlineData("P9999D", null, null, null)]
    public void ReadsTime(string? total, string? prep, string? cook, int? expected)
    {
        var draft = Parse(Recipe(("totalTime", total ?? ""), ("prepTime", prep ?? ""), ("cookTime", cook ?? "")))!;

        Assert.Equal(expected, draft.TotalMinutes);
    }

    [Fact]
    public void MakesTextPlain()
    {
        var draft = Parse(Recipe(
            ("name", "<b>Юшка</b> <script>alert(1)</script>&lt;script&gt;alert(2)&lt;/script&gt;\u202Eдомашня\u0000"),
            ("recipeIngredient", new[] { "2&nbsp;моркви", "<img src=x onerror=alert(1)>сіль" })))!;

        Assert.Equal("Юшка домашня", draft.Name);
        Assert.Equal(new[] { "2 моркви", "сіль" }, draft.Ingredients);
    }

    [Fact]
    public void KeepsEveryIngredientLineInOrder()
    {
        var lines = new[] { "2 моркви", "щось незрозуміле", "Для соусу:", "2 моркви" };

        var draft = Parse(Recipe(("recipeIngredient", lines)))!;

        Assert.Equal(lines, draft.Ingredients.Select(line => IngredientLine.Parse(line).Original));
    }

    [Fact]
    public void SaysWhatWasCut()
    {
        var draft = Parse(Recipe(
            ("name", new string('а', 201)),
            ("author", new string('б', 201)),
            ("recipeIngredient", Enumerable.Repeat(new string('в', 301), 101).ToArray()),
            ("recipeInstructions", Enumerable.Repeat(new string('г', 2001), 61).ToArray())))!;

        Assert.Equal((200, 200), (draft.Name.Length, draft.Author!.Length));
        Assert.Equal((100, 300), (draft.Ingredients.Count, draft.Ingredients[0].Length));
        Assert.Equal((60, 2000), (draft.Steps.Count, draft.Steps[0].Length));
        Assert.Equal(RecipeCut.Name | RecipeCut.Author | RecipeCut.IngredientText | RecipeCut.Ingredients
            | RecipeCut.StepText | RecipeCut.Steps, draft.Cut);
    }

    [Fact]
    public void SaysWhenThePageWasCut()
    {
        var draft = RecipeJsonLd.Parse(Page(JsonSerializer.Serialize(Recipe())) + new string(' ', 2 * 1024 * 1024))!;

        Assert.Equal(RecipeCut.Page, draft.Cut);
    }

    [Fact]
    public void RemovesTagsByWholeNameAndOutsideQuotes()
    {
        var draft = Parse(Recipe(("recipeIngredient", new[]
        {
            "<span title=\"a > b\">2 моркви</span>",
            "<style-note>сіль</style-note> морська",
            "<<b>script>alert(1)</script>перець",
            "<!-- it's > hidden -->кріп"
        })))!;

        Assert.Equal(new[] { "2 моркви", "сіль морська", "alert(1)перець", "кріп" }, draft.Ingredients);
    }

    [Fact]
    public void UnreadableStringSpoilsItsOwnRecipeOnly()
    {
        const string good = """{"@type":"Recipe","name":"Юшка","recipeIngredient":["2 моркви"]}""";

        foreach (var bad in new[]
        {
            """{"@type":"Recipe","name":"\ud800","recipeIngredient":["1"]}""",
            """{"@type":"Recipe","name":"Х","recipeIngredient":["\ud800"]}""",
            """{"@type":"\ud800"}"""
        })
        {
            Assert.Equal("Юшка", RecipeJsonLd.Parse(Page($"[{bad},{good}]"))?.Name);
        }
    }

    private static RecipeDraft WithIngredients(string json) =>
        Parse(Recipe(("recipeIngredient", JsonDocument.Parse(json).RootElement)))!;

    [Fact]
    public void ReadsEveryShapeOfIngredient()
    {
        var draft = WithIngredients("""
            ["2 моркви<br>3 яйця", "<ul><li>сіль</li><li>кріп</li></ul>", {"text":"1 л води"}, [["перець"]],
             {"@type":"PropertyValue","name":"Борошно","value":200,"unitText":"г"},
             {"@type":"ItemList","itemListElement":[{"@type":"ListItem","item":{"name":"Олія"}}]}, "", null]
            """);

        Assert.Equal(new[] { "2 моркви", "3 яйця", "сіль", "кріп", "1 л води", "перець", "Борошно 200 г", "Олія" },
            draft.Ingredients);
        Assert.Equal(RecipeCut.None, draft.Cut);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public void KeepsTextBesideAnEmptyList(string list)
    {
        var draft = WithIngredients($"[{{\"text\":\"2 моркви<br>сіль\",\"itemListElement\":{list}}}]");

        Assert.Equal(new[] { "2 моркви", "сіль" }, draft.Ingredients);
        Assert.Equal(RecipeCut.None, draft.Cut);
    }

    [Theory]
    [InlineData("""{"text":"2 моркви","item":{"name":"2 моркви"}}""")]
    [InlineData("""{"text":"2 моркви","itemListElement":[{"text":"2 моркви"}]}""")]
    [InlineData("""{"text":"2 моркви","item":"2 моркви"}""")]
    [InlineData("""{"text":"2 моркви","item":""}""")]
    public void DoesNotDoubleAWrappedIngredient(string item)
    {
        Assert.Equal(new[] { "2 моркви" }, WithIngredients($"[{item}]").Ingredients);
    }

    [Theory]
    [InlineData("""["Борошно\n200 г", {"text":"Сіль\n1 ч. л."}]""", "Борошно 200 г", "Сіль 1 ч. л.")]
    [InlineData("""[{"text":"Борошно\n200 г"}, {"item":{"text":"Сіль\n1 ч. л."}}]""", "Борошно 200 г", "Сіль 1 ч. л.")]
    [InlineData("""["200 г борошна\nсіль", ""]""", "200 г борошна", "сіль")]
    [InlineData("""[{"text":"200 г борошна\nсіль"}]""", "200 г борошна", "сіль")]
    public void CountsObjectsAsListItems(string ingredients, string first, string second)
    {
        Assert.Equal(new[] { first, second }, WithIngredients(ingredients).Ingredients);
    }

    [Theory]
    [InlineData("<style>")]
    [InlineData("<script>")]
    [InlineData("<style><script>")]
    public void HandlesUnclosedOpenersQuickly(string piece)
    {
        var junk = string.Concat(Enumerable.Repeat(piece, 2 * 1024 * 1024 / piece.Length));
        var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var inText = Page(JsonSerializer.Serialize(Recipe(("name", "Юшка " + junk[..(1024 * 1024)])), options));
        Assert.True(inText.Length < 2 * 1024 * 1024);
        var watch = Stopwatch.StartNew();

        RecipeJsonLd.Parse(junk);
        Assert.NotNull(RecipeJsonLd.Parse(inText));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
    }

    [Fact]
    public void JoinsIndentationInsideAListItem()
    {
        var draft = WithIngredients("""["Борошно\n   200 г", "Вода<br>Сіль", "<li>кріп</li><li>перець</li>"]""");

        Assert.Equal(new[] { "Борошно 200 г", "Вода", "Сіль", "кріп", "перець" }, draft.Ingredients);
    }

    [Theory]
    [InlineData("\"2 моркви\\n3 яйця\"")]
    [InlineData("[\"2 моркви\\n3 яйця\"]")]
    public void SplitsASingleStringAtLineBreaks(string ingredients)
    {
        Assert.Equal(new[] { "2 моркви", "3 яйця" }, WithIngredients(ingredients).Ingredients);
    }

    [Theory]
    [InlineData("""{"\ud800":1}""")]
    [InlineData("""{"\ud800abcd":1,"x":2}""")]
    [InlineData("""{"@type":"Recipe","name":"Х","\ud800abcdefghijklmnop":1,"recipeIngredient":["1"]}""")]
    [InlineData("""{"@graph":[{"\ud800abcd":1}]}""")]
    public void LoneSurrogateInAKeyDoesNotThrow(string bad)
    {
        const string good = """{"@type":"Recipe","name":"Юшка","recipeIngredient":["2 моркви"]}""";

        Assert.NotNull(RecipeJsonLd.Parse(Page($"[{bad},{good}]")));
        RecipeJsonLd.Parse(Page(bad));
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("""{"@id":"#x"}""")]
    [InlineData("""{"name":"Сіль","value":5,"unitCode":"GRM"}""")]
    [InlineData("""{"name":"Сіль","minValue":1,"maxValue":2}""")]
    public void SaysWhenAnIngredientCannotBeRead(string item)
    {
        Assert.Equal(RecipeCut.Unread, WithIngredients($"[\"2 моркви\",{item}]").Cut);
    }

    [Fact]
    public void ReadsTextBesideNestedStepsAndSkipsLinks()
    {
        var instructions = JsonDocument.Parse("""
            [{"@type":"HowToSection","name":"Тісто","itemListElement":[],"text":"Замісіть."},
             {"@type":"HowToSection","name":"Порожньо","itemListElement":[]},
             {"@type":"ListItem","item":"https://example.test/step-2","name":"Спечіть."},
             {"@type":"ListItem","item":{"@id":"#s","text":"Подайте."}}]
            """).RootElement;

        var draft = Parse(Recipe(("recipeInstructions", instructions)))!;

        Assert.Equal(new[] { "Замісіть.", "Спечіть.", "Подайте." }, draft.Steps);
        Assert.Equal(RecipeCut.None, draft.Cut);

        var link = JsonDocument.Parse("""[{"@type":"ListItem","item":"https://example.test/step"}]""").RootElement;
        var empty = Parse(Recipe(("recipeInstructions", link)))!;

        Assert.Empty(empty.Steps);
        Assert.Equal(RecipeCut.Unread, empty.Cut);
    }

    [Theory]
    [InlineData("""{"@type":"Recipe","name":"Юшка","recipeIngredient":["2 моркви"]};""")]
    [InlineData("""{"@type":"Recipe","name":"Юшка","recipeIngredient":["2 моркви"]} ; """)]
    [InlineData("""{"@type":"Recipe","name":"Юшка","description":"м\'яка","recipeIngredient":["2 моркви"]}""")]
    public void ForgivesCommonJsonMistakes(string json)
    {
        Assert.NotNull(RecipeJsonLd.Parse(Page(json)));
    }

    [Theory]
    [InlineData("\"P0Y0M0DT0H35M0.000S\"", "\"PT5M\"", "\"PT5M\"", 35)]
    [InlineData("\"1 година\"", "\"PT5M\"", "\"PT5M\"", null)]
    [InlineData("45", "\"PT5M\"", "\"PT5M\"", null)]
    [InlineData("null", "\"15 хв\"", "\"PT1H\"", null)]
    [InlineData("\"PT0M\"", "\"PT15M\"", "\"година\"", null)]
    public void DoesNotGuessTotalFromUnreadableTime(string total, string prep, string cook, int? expected)
    {
        var draft = RecipeJsonLd.Parse(Page(
            $$"""{"@type":"Recipe","name":"Юшка","recipeIngredient":["2 моркви"],"totalTime":{{total}},"prepTime":{{prep}},"cookTime":{{cook}}}"""))!;

        Assert.Equal(expected, draft.TotalMinutes);
    }

    [Fact]
    public void SkipsDeeplyNestedJson()
    {
        var deep = new string('[', 100_000) + new string(']', 100_000);

        Assert.NotNull(RecipeJsonLd.Parse(Page(deep) + Page(JsonSerializer.Serialize(Recipe()))));
    }

    [Theory]
    [InlineData("<")]
    [InlineData("<a ")]
    [InlineData("<a b='")]
    [InlineData("<<b>")]
    [InlineData("<!--")]
    [InlineData("<script type=\"application/ld+json\">")]
    [InlineData("</script")]
    [InlineData("<script type=\"application/ld+json\">{}</script>")]
    public void HandlesTwoMegabytesOfJunkQuickly(string piece)
    {
        var junk = string.Concat(Enumerable.Repeat(piece, 2 * 1024 * 1024 / piece.Length));
        // Unescaped, so that the text reaches the tag remover inside a page under the size limit.
        var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var inText = Page(JsonSerializer.Serialize(Recipe(("name", "Юшка " + junk[..(512 * 1024)])), options)
            .Replace("</s", "<\\/s").Replace("<!--", "<\\u0021--"));
        Assert.True(inText.Length < 2 * 1024 * 1024);
        var watch = Stopwatch.StartNew();

        RecipeJsonLd.Parse(junk);
        var draft = RecipeJsonLd.Parse(inText);

        Assert.NotNull(draft);
        Assert.False(draft.Cut.HasFlag(RecipeCut.Page));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
    }
}
