using BuyAndCook.Web.Import;

namespace BuyAndCook.Web.Tests;

public class IngredientLineTests
{
    [Theory]
    [InlineData("2 ст. л. олії", "Олії", 2, "ст. л.")]
    [InlineData("Олія – 2 ст. л.", "Олія", 2, "ст. л.")]
    [InlineData("Олія - 2 ст.л", "Олія", 2, "ст. л.")]
    [InlineData("3 столові ложки меду", "Меду", 3, "ст. л.")]
    [InlineData("1 чайна ложка соди", "Соди", 1, "ч. л.")]
    [InlineData("Сіль: 1 ч.л.", "Сіль", 1, "ч. л.")]
    [InlineData("200 г борошна", "Борошна", 200, "г")]
    [InlineData("200гр. борошна", "Борошна", 200, "г")]
    [InlineData("500 грамів гарбуза", "Гарбуза", 500, "г")]
    [InlineData("Борошно 200 г", "Борошно", 200, "г")]
    [InlineData("1,5 кг картоплі", "Картоплі", 1.5, "кг")]
    [InlineData("1.5 л води", "Води", 1.5, "л")]
    [InlineData("½ л молока", "Молока", 0.5, "л")]
    [InlineData("¼ ч. л. перцю", "Перцю", 0.25, "ч. л.")]
    [InlineData("¾ склянки цукру", "Цукру", 0.75, "склянка")]
    [InlineData("1½ склянки води", "Води", 1.5, "склянка")]
    [InlineData("1/2 пучок кропу", "Кропу", 0.5, "пучок")]
    [InlineData("1 1/2 л води", "Води", 1.5, "л")]
    [InlineData("2-3 яйця", "Яйця", 3, "шт")]
    [InlineData("Цибуля — 1–2 шт.", "Цибуля", 2, "шт")]
    [InlineData("Цибуля 2-3 шт", "Цибуля", 3, "шт")]
    [InlineData("Яйця - 3", "Яйця", 3, "шт")]
    [InlineData("3 зубчики часнику", "Часнику", 3, "зубчик")]
    [InlineData("250 мл вершків", "Вершків", 250, "мл")]
    [InlineData("100 мг шафрану", "Шафрану", 100, "мг")]
    [InlineData("1 банка горошку", "Горошку", 1, "банка")]
    [InlineData("1 головка капусти", "Капусти", 1, "головка")]
    [InlineData("2 пакетики желатину", "Желатину", 2, "пакетик")]
    [InlineData("- 2 огірки;", "Огірки", 2, "шт")]
    [InlineData("Щіпка солі", "Солі", 1, "щіпка")]
    [InlineData("Мускатний горіх – дрібка", "Мускатний горіх", 1, "щіпка")]
    [InlineData("2 щіпки кориці", "Кориці", 2, "щіпка")]
    [InlineData("Сіль за смаком", "Сіль", 0, "за смаком")]
    [InlineData("Перець — до смаку", "Перець", 0, "за смаком")]
    [InlineData("За смаком: кріп", "Кріп", 0, "за смаком")]
    [InlineData("Зелень (за бажанням)", "Зелень", 0, "за смаком")]
    public void ReadsLine(string line, string name, double quantity, string unit)
    {
        Assert.Equal(new IngredientLine(line, name, quantity, unit, true), IngredientLine.Parse(line));
    }

    [Theory]
    [InlineData("Лавровий лист")]
    [InlineData("Для начинки:")]
    [InlineData("сіль та перець")]
    [InlineData("2 ложки меду")]
    [InlineData("1 пачка масла")]
    [InlineData("1/2 пучка кропу")]
    [InlineData("пів лимона")]
    [InlineData("кілька листків м'яти")]
    [InlineData("100 г + 50 г масла")]
    [InlineData("200 г борошна 100 г цукру")]
    [InlineData("Борошно 1 000 г")]
    [InlineData("1 000 г борошна")]
    [InlineData("-5 г солі")]
    [InlineData("0 г солі")]
    [InlineData("1/0 л води")]
    [InlineData("3-2 яйця")]
    [InlineData("99999999999999999999 г солі")]
    [InlineData("٣ яйця")]
    [InlineData("200 г")]
    [InlineData("2 ст. л.")]
    [InlineData("за смаком")]
    public void KeepsUnreadLineWhole(string line)
    {
        Assert.Equal(new IngredientLine(line, line, 0, "за смаком", false), IngredientLine.Parse(line));
    }

    [Fact]
    public void KeepsOriginalAndRemovesControlCharacters()
    {
        var parsed = IngredientLine.Parse("  2\u00a0ст.\tл.   \u202Eолії\u0007 ");

        Assert.Equal("Олії", parsed.Name);
        Assert.Equal("  2\u00a0ст.\tл.   \u202Eолії\u0007 ", parsed.Original);
    }

    [Fact]
    public void LongLineStaysWholeAndIsQuick()
    {
        var line = "1 " + new string('а', 500_000) + " - 2";
        var parsed = IngredientLine.Parse(line);

        Assert.False(parsed.Recognised);
        Assert.Equal(line, parsed.Name);
    }

    [Fact]
    public void SampleRecipeLinesAreRead()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "recipes.json");
        using var sample = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var lines = sample.RootElement.GetProperty("recipes").EnumerateArray()
            .SelectMany(recipe => recipe.GetProperty("ingredients").EnumerateArray())
            .Select(item => (
                Name: item.GetProperty("name").GetString()!,
                Quantity: item.GetProperty("quantity").GetDouble(),
                Unit: item.GetProperty("unit").GetString()!))
            .ToList();

        Assert.NotEmpty(lines);
        foreach (var (name, quantity, unit) in lines.Where(line => line.Quantity > 0))
        {
            var parsed = IngredientLine.Parse($"{name} – {quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)} {unit}");
            Assert.True(parsed.Recognised, parsed.Original);
            Assert.Equal(quantity, parsed.Quantity);
        }
    }
}
