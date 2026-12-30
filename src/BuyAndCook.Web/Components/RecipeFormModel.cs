using System.Globalization;
using System.Text.RegularExpressions;
using BuyAndCook.Domain.Models;
using BuyAndCook.Web.Data;
using BuyAndCook.Web.Import;

namespace BuyAndCook.Web.Components;

/// <summary>What is typed into the recipe form, as text: nothing is converted until it is saved.</summary>
public sealed class RecipeFormModel
{
    public const string ToTaste = "за смаком";
    public const string OtherUnit = "інша";
    public const int MaxFieldLength = 20_000; // of a paste: two copies of it fit into one message
    public static readonly string[] Units =
        ["г", "кг", "мл", "л", "ч. л.", "ст. л.", "шт", "зубчик", "щіпка", "пучок", "банка", "головка", "пакетик", "склянка", "мг", ToTaste];

    public sealed class Row
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Amount { get; set; } = "";
        public string Unit { get; set; } = ""; // empty: not chosen
        public string Other { get; set; } = "";
        public bool Unrecognised { get; set; } // a pasted line that stays whole
        public Stored? Loaded { get; set; } // null: not from a stored recipe

        public bool IsEmpty() => string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(Amount) && Unit.Length == 0;
    }

    /// <summary>
    /// The texts a stored ingredient filled its row with, and its amount and unit as stored. While the texts are
    /// untouched the stored pair is saved: the form would round it or choose a unit of its own.
    /// </summary>
    public sealed record Stored(string Amount, string Unit, string Other, double Quantity, string StoredUnit);

    public sealed class Step
    {
        public int Id { get; set; }
        public string Text { get; set; } = "";
    }

    public string Name { get; set; } = "";
    public List<Row> Ingredients { get; set; } = [new() { Id = 1 }];
    public List<Step> Steps { get; set; } = [new() { Id = 2 }];
    public string Paste { get; set; } = "";
    public string Servings { get; set; } = "";
    public string Hours { get; set; } = "";
    public string Minutes { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string Author { get; set; } = "";
    public int LastId { get; set; } = 2;
    public string Link { get; set; } = ""; // of the page to import: not a part of the recipe
    public RecipeCut? Imported { get; set; } // null: not filled from a page
    public string ImportedFrom { get; set; } = ""; // the site of that page

    public string? Version { get; set; } // of the stored recipe the form started from; null: a new one

    // Sent with every save of this form, so that a repeated one does not add a second recipe.
    public string SubmissionId { get; set; } = NewSubmissionId();

    public static string NewSubmissionId() => Guid.NewGuid().ToString("N");

    public bool IsEmpty() => string.IsNullOrWhiteSpace(Name + Paste + Servings + Hours + Minutes + SourceUrl + Author)
        && Ingredients.All(row => row.IsEmpty()) && Steps.All(step => string.IsNullOrWhiteSpace(step.Text));

    /// <summary>The form of a stored own recipe.</summary>
    public static RecipeFormModel Of(VersionedRecipe recipe)
    {
        var model = new RecipeFormModel
        {
            Name = recipe.Name, SourceUrl = recipe.SourceUrl ?? "", Author = recipe.Author ?? "",
            Ingredients = [], Steps = [], LastId = 0, Version = recipe.Version
        };
        model.SetNumbers(recipe.Servings, recipe.TotalMinutes);
        foreach (var ingredient in recipe.Ingredients)
        {
            var row = model.AddRow();
            row.Name = ingredient.Name;
            row.Amount = ingredient.Quantity > 0 ? ingredient.Quantity.ToString("0.###############", CultureInfo.GetCultureInfo("uk-UA")) : "";
            var listed = ingredient.Unit.Length == 0 || Units.Contains(ingredient.Unit);
            row.Unit = listed ? ingredient.Unit : OtherUnit;
            row.Other = listed ? "" : ingredient.Unit;
            row.Loaded = new(row.Amount, row.Unit, row.Other, ingredient.Quantity, ingredient.Unit);
        }

        foreach (var text in recipe.Steps)
        {
            model.AddStep().Text = text;
        }

        if (model.Ingredients.Count == 0)
        {
            model.AddRow();
        }

        if (model.Steps.Count == 0)
        {
            model.AddStep();
        }

        return model;
    }

    /// <summary>Takes everything from another form. The object stays: the page holds it too.</summary>
    public void CopyFrom(RecipeFormModel other)
    {
        foreach (var property in typeof(RecipeFormModel).GetProperties().Where(property => property.CanWrite))
        {
            property.SetValue(this, property.GetValue(other));
        }
    }

    private void SetNumbers(int? servings, int? totalMinutes)
    {
        Servings = servings?.ToString(CultureInfo.InvariantCulture) ?? "";
        Hours = totalMinutes >= 60 ? (totalMinutes.Value / 60).ToString(CultureInfo.InvariantCulture) : "";
        Minutes = totalMinutes % 60 > 0 ? (totalMinutes.Value % 60).ToString(CultureInfo.InvariantCulture) : "";
    }

    public Row AddRow()
    {
        var row = new Row { Id = ++LastId };
        Ingredients.Add(row);
        return row;
    }

    public Step AddStep()
    {
        var step = new Step { Id = ++LastId };
        Steps.Add(step);
        return step;
    }

    /// <summary>Turns the pasted lines into rows. False, and nothing changes, when they would not fit into one recipe.</summary>
    public bool AddPasted()
    {
        var lines = Paste.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)).ToList();
        if (Ingredients.Count(row => !row.IsEmpty()) + lines.Count > UserStore.MaxIngredients)
        {
            return false;
        }

        if (lines.Count > 0)
        {
            Ingredients.RemoveAll(row => row.IsEmpty());
        }

        foreach (var line in lines)
        {
            AddLine(line);
        }

        Paste = "";
        return true;
    }

    private void AddLine(string text)
    {
        var line = IngredientLine.Parse(text);
        var row = AddRow();
        row.Name = line.Name;
        row.Unrecognised = !line.Recognised;
        if (line.Recognised)
        {
            row.Amount = line.Quantity > 0 ? line.Quantity.ToString("0.###", CultureInfo.GetCultureInfo("uk-UA")) : "";
            row.Unit = line.Unit;
        }
    }

    /// <summary>Replaces the recipe in the form with the one of a page: a new recipe, so a new submission id.</summary>
    public void Fill(RecipeDraft recipe, Uri source)
    {
        Name = recipe.Name;
        Ingredients = [];
        foreach (var line in recipe.Ingredients)
        {
            AddLine(line);
        }

        Steps = [];
        foreach (var text in recipe.Steps)
        {
            AddStep().Text = text;
        }

        if (Steps.Count == 0)
        {
            AddStep();
        }

        Paste = "";
        SetNumbers(recipe.Servings, recipe.TotalMinutes);
        SourceUrl = source.AbsoluteUri;
        Author = recipe.Author ?? "";
        Imported = recipe.Cut;
        ImportedFrom = source.Host;
        SubmissionId = NewSubmissionId();
    }

    public const string NoRecipe = "На цій сторінці немає даних рецепта. Додай рецепт вручну нижче.";

    /// <summary>The words for every reason why a page was not read, with a way on.</summary>
    public static string Explain(RecipeFetchError error) => error switch
    {
        RecipeFetchError.BadAddress => "Це не схоже на посилання: потрібна адреса, що починається з https://.",
        RecipeFetchError.NotAllowed => "Цю адресу відкрити не можна.",
        RecipeFetchError.Robots => "Сайт не дозволяє читати цю сторінку.",
        RecipeFetchError.NotFound => "Такої сторінки немає. Перевір посилання.",
        RecipeFetchError.NotHtml => "За цим посиланням не вебсторінка.",
        RecipeFetchError.TooLarge => "Сторінка завелика, щоб її прочитати.",
        RecipeFetchError.Timeout => "Сайт не відповів вчасно.",
        RecipeFetchError.Limit => "Забагато запитів поспіль. Спробуй ще раз за кілька хвилин.",
        _ => "Не вдалося відкрити сторінку."
    } + " Додай рецепт вручну нижче.";

    /// <summary>What a page had and the form did not get.</summary>
    public static IEnumerable<string> Notes(RecipeCut cut)
    {
        (RecipeCut Cut, string Text)[] notes =
        [
            (RecipeCut.Page, "Сторінка завелика: прочитано лише її початок. Перевір, чи є всі інгредієнти й кроки."),
            (RecipeCut.Name, "Назву рецепта скорочено. Перевір її."),
            (RecipeCut.Author, "Ім'я автора скорочено. Перевір його."),
            (RecipeCut.IngredientText, "Деякі інгредієнти скорочено: порівняй їх зі сторінкою."),
            (RecipeCut.Ingredients, $"Взято лише перші {UserStore.MaxIngredients} інгредієнтів, решти у формі немає."),
            (RecipeCut.StepText, "Деякі кроки скорочено: порівняй їх зі сторінкою."),
            (RecipeCut.Steps, $"Взято лише перші {UserStore.MaxSteps} кроків, решти у формі немає."),
            (RecipeCut.Unread, "Частину інгредієнтів або кроків не вдалося прочитати: порівняй зі сторінкою."),
            (RecipeCut.ServingsUnread, "Порції на сторінці не вдалося прочитати: впиши їх вручну."),
            (RecipeCut.TimeUnread, "Час приготування на сторінці не вдалося прочитати: впиши його вручну."),
            (RecipeCut.AuthorUnread, "Автора на сторінці не вдалося прочитати: впиши його вручну.")
        ];
        return notes.Where(note => cut.HasFlag(note.Cut)).Select(note => note.Text);
    }

    /// <summary>"1,5", "1.5", "1/2", "½", "1 1/2"; empty is 0, an unknown amount. Null when it is not a number.</summary>
    public static double? ParseAmount(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return 0;
        }

        var match = Regex.Match(text, @"^(?:(?<w>[0-9]+)(?:\s+(?=[0-9]+/)|\s*(?=[½¼¾⅓⅔⅛])))?(?:(?<t>[0-9]+)/(?<b>[0-9]+)|(?<f>[½¼¾⅓⅔⅛]))$");
        double value;
        if (match.Success)
        {
            var whole = match.Groups["w"].Success ? Number(match.Groups["w"].Value) : 0;
            var part = match.Groups["f"].Value switch
            {
                "½" => 0.5, "¼" => 0.25, "¾" => 0.75, "⅓" => 1.0 / 3, "⅔" => 2.0 / 3, "⅛" => 0.125,
                _ => Number(match.Groups["t"].Value) / Number(match.Groups["b"].Value)
            };
            value = whole + part;
        }
        else if (Regex.IsMatch(text, @"^[0-9]+([.,][0-9]+)?$"))
        {
            value = Number(text.Replace(',', '.'));
        }
        else
        {
            return null;
        }

        // An amount too small to keep stays as it is: rounded to 0 it would read as unknown.
        return !double.IsFinite(value) ? null : value > 0 && Math.Round(value, 3) == 0 ? value : Math.Round(value, 3);

        static double Number(string digits) => double.Parse(digits, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The draft for the store, or the errors by field, in the order of the form. Keys: "name", "ing-{id}-name",
    /// "ing-{id}-amount", "ing-{id}-unit", "ingredients", "paste", "step-{id}", "steps", "servings", "time", "source".
    /// </summary>
    public (OwnRecipeDraft? Draft, List<(string Key, string Text)> Errors) Check()
    {
        var errors = new List<(string, string)>();
        void Fail(string key, OwnRecipeError error) => errors.Add((key, Explain(error)));

        if (Name.Trim().Length == 0)
        {
            errors.Add(("name", "Напиши назву рецепта."));
        }
        else if (Name.Trim().Length > UserStore.MaxNameLength)
        {
            Fail("name", OwnRecipeError.InvalidName);
        }

        var ingredients = new List<Ingredient?>();
        foreach (var row in Ingredients.Where(row => !row.IsEmpty()))
        {
            var key = $"ing-{row.Id}-";
            var name = row.Name.Trim();
            if (name.Length == 0)
            {
                errors.Add((key + "name", "Напиши назву інгредієнта або прибери рядок."));
            }
            else if (name.Length > UserStore.MaxNameLength)
            {
                errors.Add((key + "name", $"Назва інгредієнта задовга: не більше {UserStore.MaxNameLength} знаків."));
            }

            if (row.Loaded is { } was && (was.Amount, was.Unit, was.Other) == (row.Amount, row.Unit, row.Other))
            {
                ingredients.Add(new Ingredient(name, was.Quantity, was.StoredUnit));
                continue;
            }

            var amount = ParseAmount(row.Amount);
            var unit = (row.Unit == OtherUnit ? row.Other : row.Unit).Trim();
            if (amount == null)
            {
                errors.Add((key + "amount", "Напиши кількість числом, наприклад 1,5 або 1/2, чи лиши поле порожнім."));
            }
            else if (amount > 0 && Math.Round(amount.Value, 3) == 0)
            {
                errors.Add((key + "amount", "Кількість замала: вибери меншу одиницю, наприклад г замість кг."));
            }
            else if (amount > UserStore.MaxQuantity)
            {
                errors.Add((key + "amount", "Кількість завелика: не більше 1 000 000."));
            }
            else if (amount > 0 && unit == ToTaste)
            {
                errors.Add((key + "amount", "Для «за смаком» кількість не потрібна: прибери число або вибери іншу одиницю."));
            }

            if (row.Unit == OtherUnit && unit.Length == 0)
            {
                errors.Add((key + "unit", "Напиши свою одиницю або вибери іншу зі списку."));
            }
            else if (unit.Length > UserStore.MaxUnitLength)
            {
                errors.Add((key + "unit", $"Одиниця задовга: не більше {UserStore.MaxUnitLength} знаків."));
            }

            ingredients.Add(new Ingredient(name, amount ?? 0, amount > 0 ? (unit.Length > 0 ? unit : "шт") : ToTaste));
        }

        if (ingredients.Count > UserStore.MaxIngredients)
        {
            Fail("ingredients", OwnRecipeError.TooManyIngredients);
        }

        // Text left in the paste field would be lost without a word.
        if (!string.IsNullOrWhiteSpace(Paste))
        {
            errors.Add(("paste", "Натисни «Додати з тексту» або очисти це поле."));
        }

        // The store keeps no line breaks inside a step: each line is a step of its own.
        var steps = new List<string?>();
        foreach (var step in Steps)
        {
            var lines = step.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Any(line => line.Length > UserStore.MaxStepLength))
            {
                Fail($"step-{step.Id}", OwnRecipeError.StepTooLong);
            }

            steps.AddRange(lines);
        }

        if (steps.Count > UserStore.MaxSteps)
        {
            Fail("steps", OwnRecipeError.TooManySteps);
        }

        int? servings = null;
        if (Servings.Trim().Length > 0)
        {
            if (Whole(Servings) is >= 1 and <= 100 and var count)
            {
                servings = (int)count;
            }
            else
            {
                Fail("servings", OwnRecipeError.InvalidServings);
            }
        }

        int? minutes = null;
        if ((Hours + Minutes).Trim().Length > 0)
        {
            if (Whole(Hours) * 60 + Whole(Minutes) is >= 1 and <= 10080 and var total)
            {
                minutes = (int)total;
            }
            else
            {
                Fail("time", OwnRecipeError.InvalidTotalMinutes);
            }
        }

        var source = SourceUrl.Trim();
        if (source.Length > 0 && !(Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)))
        {
            Fail("source", OwnRecipeError.InvalidSourceUrl);
        }

        return errors.Count > 0
            ? (null, errors)
            : (new OwnRecipeDraft(Name, ingredients, steps, source, Author, servings, minutes), errors);

        // Empty is 0; anything but digits is null and fails the range above.
        static long? Whole(string text) => text.Trim().Length == 0 ? 0
            : int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>The words for every limit of the store.</summary>
    public static string Explain(OwnRecipeError error) => error switch
    {
        OwnRecipeError.TooManyRecipes => $"У тебе вже {UserStore.MaxOwnRecipes} власних рецептів, це найбільше. Видали якийсь, щоб додати новий.",
        OwnRecipeError.InvalidName => $"Назва рецепта має бути від 1 до {UserStore.MaxNameLength} знаків.",
        OwnRecipeError.InvalidSourceUrl => "Посилання має починатися з http:// або https://.",
        OwnRecipeError.InvalidServings => "Порції: ціле число від 1 до 100.",
        OwnRecipeError.InvalidTotalMinutes => "Час: цілі числа, разом від 1 хвилини до 168 годин.",
        OwnRecipeError.TooManyIngredients => $"Забагато інгредієнтів: не більше {UserStore.MaxIngredients}.",
        OwnRecipeError.InvalidIngredient => $"Перевір інгредієнти: назва до {UserStore.MaxNameLength} знаків, одиниця до {UserStore.MaxUnitLength}, кількість до 1 000 000.",
        OwnRecipeError.TooManySteps => $"Забагато кроків: не більше {UserStore.MaxSteps}.",
        OwnRecipeError.StepTooLong => $"Крок задовгий: не більше {UserStore.MaxStepLength} знаків. Поділи його на кілька.",
        OwnRecipeError.TooLarge => "Рецепт завеликий. Скороти кроки чи назви інгредієнтів.",
        _ => "Не вдалося зберегти рецепт."
    };

    /// <summary>The field an error of the store belongs to; null for the recipe as a whole.</summary>
    public static string? FieldOf(OwnRecipeError error) => error switch
    {
        OwnRecipeError.InvalidName => "name",
        OwnRecipeError.InvalidSourceUrl => "source",
        OwnRecipeError.InvalidServings => "servings",
        OwnRecipeError.InvalidTotalMinutes => "time",
        OwnRecipeError.TooManyIngredients => "ingredients",
        OwnRecipeError.TooManySteps => "steps",
        _ => null
    };
}
