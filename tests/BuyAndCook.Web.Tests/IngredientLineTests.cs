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
    [InlineData("0,125 кг дріжджів", "Дріжджів", 0.125, "кг")]
    [InlineData("1.25 л води", "Води", 1.25, "л")]
    [InlineData("200 г сметани 20%", "Сметани 20%", 200, "г")]
    [InlineData("2 яйця (по 60 г)", "Яйця (по 60 г)", 2, "шт")]
    [InlineData("1 півень", "Півень", 1, "шт")]
    [InlineData("⅓ склянки цукру", "Цукру", 0.333, "склянка")]
    [InlineData("⅔ л води", "Води", 0.667, "л")]
    [InlineData("1⅛ кг борошна", "Борошна", 1.125, "кг")]
    [InlineData("1 яйце (приблизно 60 г)", "Яйце (приблизно 60 г)", 1, "шт")]
    [InlineData("200 г сиру (20%)", "Сиру (20%)", 200, "г")]
    [InlineData("50 горошин перцю", "Горошин перцю", 50, "шт")]
    [InlineData("1 яйце (приблизно 1,5 кг)", "Яйце (приблизно 1,5 кг)", 1, "шт")]
    [InlineData("200 г сиру (по 0.5 кг)", "Сиру (по 0.5 кг)", 200, "г")]
    [InlineData("1 банка квасолі (400 г)", "Квасолі (400 г)", 1, "банка")]
    [InlineData("1 цибулина (100 г)", "Цибулина (100 г)", 1, "шт")]
    [InlineData("2 молока (1,5 л)", "Молока (1,5 л)", 2, "шт")]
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
    [InlineData("200 г масла (50 г)")]
    [InlineData("1 банка квасолі (2 шт)")]
    [InlineData("Цибуля та морква – по 1 шт.")]
    [InlineData("Сіль, цукор – по 1 ч. л.")]
    [InlineData("по 1 ст. л. оцту та олії")]
    [InlineData("Оцет і олія по 1 ст. л.")]
    [InlineData("2 яйця (+ 1 для змащування)")]
    [InlineData("200 г масла (і ще 50 г)")]
    [InlineData("200 г борошна (2 склянки)")]
    [InlineData("2 яйця (по 1 шт)")]
    [InlineData("200 г масла (+ трохи)")]
    [InlineData("1 яйце ⅓")]
    [InlineData("200 г борошна і ⅓ склянки")]
    [InlineData("⅕ л води")]
    [InlineData("21/2 склянки борошна")]
    [InlineData("11/2 л води")]
    [InlineData("1 3/2 л води")]
    [InlineData("2/0 л води")]
    [InlineData("1 ст борошна")]
    [InlineData("1 ч соди")]
    [InlineData("2 великі ст меду")]
    [InlineData("Борошно - 500")]
    [InlineData("51 горошина перцю")]
    [InlineData("200 g butter")]
    [InlineData("2 см кореня імбиру")]
    [InlineData("1 десертна ложка меду")]
    [InlineData("2 великі ложки меду")]
    [InlineData("1 неповна склянка борошна")]
    [InlineData("2 з половиною склянки борошна")]
    [InlineData("2 склянки з половиною борошна")]
    [InlineData("2 і пів склянки борошна")]
    [InlineData("1 дес. л. меду")]
    [InlineData("2 дл молока")]
    [InlineData("1 чашка рису")]
    [InlineData("1 стак. води")]
    [InlineData("2 яйця або жовтки")]
    [InlineData("1 (склянка) борошна")]
    [InlineData("2 великі зубчики часнику")]
    [InlineData("1 велика банка горошку")]
    [InlineData("1 уп. дріжджів")]
    [InlineData("2 відра води")]
    [InlineData("1 пляшка вина")]
    [InlineData("3 качани кукурудзи")]
    [InlineData("1.000 г борошна")]
    [InlineData("1,000 г борошна")]
    [InlineData("1.500 мл води")]
    [InlineData("Борошно – 1.000 г")]
    [InlineData("1,000 кг солі")]
    [InlineData("1-1.500 л води")]
    [InlineData("2 яйця і 3 жовтки")]
    [InlineData("2 яйця та 3 жовтки")]
    [InlineData("2 моркви 3 яйця")]
    [InlineData("١ яйце")]
    [InlineData("१ яйце")]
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
