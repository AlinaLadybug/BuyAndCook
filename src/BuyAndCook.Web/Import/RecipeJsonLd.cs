using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BuyAndCook.Web.Import;

/// <summary>What was shortened or left out because of a limit.</summary>
[Flags]
public enum RecipeCut
{
    None = 0,
    Page = 1,
    Name = 2,
    Author = 4,
    IngredientText = 8,
    Ingredients = 16,
    StepText = 32,
    Steps = 64
}

public sealed record RecipeDraft(
    string Name,
    string? Author,
    IReadOnlyList<string> Ingredients,
    IReadOnlyList<string> Steps,
    int? Servings,
    int? TotalMinutes,
    RecipeCut Cut);

/// <summary>
/// Reads the schema.org Recipe of an untrusted HTML page. All text comes out as plain text; the caller
/// still has to encode it on output.
/// </summary>
public static class RecipeJsonLd
{
    private const int MaxPage = 2 * 1024 * 1024;
    private const int MaxName = 200;
    private const int MaxIngredient = 300;
    private const int MaxStep = 2000;
    private const int MaxIngredients = 100;
    private const int MaxSteps = 60;
    private const int MaxMinutes = 7 * 24 * 60;

    private static readonly JsonDocumentOptions Json = new()
    {
        MaxDepth = 64,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly string[] Wrappers = { "<!--", "-->", "<![CDATA[", "]]>", "//", "/*", "*/" };
    private static readonly string[] RawText = { "script", "style", "textarea", "title" };
    private static readonly string[] BlockTags = { "br", "p", "div", "li", "ul", "ol", "tr", "h1", "h2", "h3", "h4", "h5", "h6" };

    private static readonly Regex Duration = new(
        @"^P(?:(\d{1,4})D)?(?:T(?:(\d{1,5})H)?(?:(\d{1,6})M)?(?:(\d{1,7})S)?)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex Yield = new(
        @"^(?:на\s+)?(\d{1,4})(?:\s*[-–—]\s*(\d{1,4}))?(\s*(?:порці[яїюй]|особ[аиу]?|осіб|люд(?:ин[аиу]|ей)|персон[аиу]?|servings?|portions?|persons?|people)\.?)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static RecipeDraft? Parse(string html)
    {
        var cut = RecipeCut.None;
        if (html.Length > MaxPage)
        {
            html = html[..MaxPage];
            cut = RecipeCut.Page;
        }

        foreach (var block in Blocks(html))
        {
            try
            {
                using var document = JsonDocument.Parse(EscapeControls(Unwrap(block)), Json);
                foreach (var node in Recipes(document.RootElement))
                {
                    if (Draft(node, cut) is { } draft)
                    {
                        return draft;
                    }
                }
            }
            // InvalidOperationException: an escaped lone surrogate in a string or a key.
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
            {
            }
        }

        return null;
    }

    private static RecipeDraft? Draft(JsonElement recipe, RecipeCut cut)
    {
        var name = Cap(OneLine(Text(recipe, "name")), MaxName, RecipeCut.Name, ref cut);

        var ingredients = new List<string>();
        var lines = Property(recipe, "recipeIngredient") ?? Property(recipe, "ingredients");
        foreach (var line in IngredientTexts(lines))
        {
            if (ingredients.Count == MaxIngredients)
            {
                cut |= RecipeCut.Ingredients;
                break;
            }

            ingredients.Add(Cap(line, MaxIngredient, RecipeCut.IngredientText, ref cut));
        }

        if (name.Length == 0 || ingredients.Count == 0)
        {
            return null;
        }

        var steps = new List<string>();
        foreach (var step in StepTexts(Property(recipe, "recipeInstructions")))
        {
            if (steps.Count == MaxSteps)
            {
                cut |= RecipeCut.Steps;
                break;
            }

            steps.Add(Cap(step, MaxStep, RecipeCut.StepText, ref cut));
        }

        var author = Author(Property(recipe, "author"));
        if (author != null)
        {
            author = Cap(author, MaxName, RecipeCut.Author, ref cut);
        }

        return new RecipeDraft(name, author, ingredients, steps, Servings(Property(recipe, "recipeYield")),
            TotalMinutes(recipe), cut);
    }

    // ---- HTML ----

    /// <summary>Contents of the ld+json scripts. One forward pass, the way a browser tokenizes tags.</summary>
    private static IEnumerable<string> Blocks(string html)
    {
        var at = 0;
        while ((at = html.IndexOf('<', at)) >= 0)
        {
            if (string.CompareOrdinal(html, at, "<!--", 0, 4) == 0)
            {
                var end = html.IndexOf("-->", at + 4, StringComparison.Ordinal);
                if (end < 0)
                {
                    yield break;
                }

                at = end + 3;
                continue;
            }

            var i = at + 1;
            if (i >= html.Length || !(char.IsAsciiLetter(html[i]) || html[i] is '/' or '!'))
            {
                at = i;
                continue;
            }

            var start = i++;
            while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] is not ('/' or '>'))
            {
                i++;
            }

            var tag = html[start..Math.Min(i, start + 10)].ToLowerInvariant();
            var type = TypeAttribute(html, ref i);
            at = i;
            if (!RawText.Contains(tag))
            {
                continue;
            }

            var close = ClosingTag(html, tag, i);
            if (tag == "script" && type != null
                && WebUtility.HtmlDecode(type).Split(';')[0].Trim().Equals("application/ld+json", StringComparison.OrdinalIgnoreCase))
            {
                yield return html[i..close];
            }

            at = close;
        }
    }

    /// <summary>Walks the attributes, leaves the position after the '>' and returns the value of "type".</summary>
    private static string? TypeAttribute(string html, ref int i)
    {
        string? type = null;
        while (i < html.Length && html[i] != '>')
        {
            if (char.IsWhiteSpace(html[i]) || html[i] == '/')
            {
                i++;
                continue;
            }

            var nameStart = i++;
            while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] is not ('=' or '/' or '>'))
            {
                i++;
            }

            var isType = i - nameStart == 4 && string.Compare(html, nameStart, "type", 0, 4, StringComparison.OrdinalIgnoreCase) == 0;
            SkipSpace(html, ref i);
            if (i >= html.Length || html[i] != '=')
            {
                continue;
            }

            i++;
            SkipSpace(html, ref i);
            int valueStart = i, valueEnd;
            if (i < html.Length && html[i] is '"' or '\'')
            {
                var quote = html[i];
                valueStart = ++i;
                var end = html.IndexOf(quote, i);
                valueEnd = end < 0 ? html.Length : end;
                i = Math.Min(valueEnd + 1, html.Length);
            }
            else
            {
                while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] != '>')
                {
                    i++;
                }

                valueEnd = i;
            }

            if (isType)
            {
                type ??= html[valueStart..valueEnd];
            }
        }

        if (i < html.Length)
        {
            i++;
        }

        return type;
    }

    private static void SkipSpace(string html, ref int i)
    {
        while (i < html.Length && char.IsWhiteSpace(html[i]))
        {
            i++;
        }
    }

    private static int ClosingTag(string html, string tag, int from)
    {
        var closing = "</" + tag;
        while ((from = html.IndexOf(closing, from, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var after = from + closing.Length;
            if (after >= html.Length || char.IsWhiteSpace(html[after]) || html[after] is '/' or '>')
            {
                return from;
            }

            from = after;
        }

        return html.Length;
    }

    // ---- JSON ----

    /// <summary>Removes HTML comment and CDATA markers around the JSON, commented out or not.</summary>
    private static string Unwrap(string block)
    {
        var span = block.AsSpan().Trim().TrimStart('\uFEFF');
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var wrapper in Wrappers)
            {
                if (span.StartsWith(wrapper))
                {
                    span = span[wrapper.Length..].TrimStart();
                    changed = true;
                }

                if (span.EndsWith(wrapper))
                {
                    span = span[..^wrapper.Length].TrimEnd();
                    changed = true;
                }
            }
        }

        return span.ToString();
    }

    /// <summary>Sites put raw line breaks inside JSON strings; browsers' readers accept them, ours does not.</summary>
    private static string EscapeControls(string json)
    {
        var result = new StringBuilder(json.Length);
        bool inString = false, escaped = false;
        foreach (var c in json)
        {
            if (inString && c < ' ')
            {
                if (escaped)
                {
                    result.Length--;
                    escaped = false;
                }

                result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                continue;
            }

            result.Append(c);
            if (escaped)
            {
                escaped = false;
            }
            else if (c == '\\')
            {
                escaped = inString;
            }
            else if (c == '"')
            {
                inString = !inString;
            }
        }

        return result.ToString();
    }

    // Recursion here and below is bounded by JsonDocumentOptions.MaxDepth.
    private static IEnumerable<JsonElement> Recipes(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                foreach (var recipe in Recipes(item))
                {
                    yield return recipe;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            if (IsRecipe(Property(element, "@type")))
            {
                yield return element;
            }

            if (Property(element, "@graph") is { } graph)
            {
                foreach (var recipe in Recipes(graph))
                {
                    yield return recipe;
                }
            }
        }
    }

    private static bool IsRecipe(JsonElement? type) => Items(type).Any(item =>
        item.ValueKind == JsonValueKind.String
        && item.GetString()!.Split('/', ':')[^1].Equals("Recipe", StringComparison.OrdinalIgnoreCase));

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    /// <summary>The elements of an array, or the value itself.</summary>
    private static IEnumerable<JsonElement> Items(JsonElement? element) => element switch
    {
        null => Enumerable.Empty<JsonElement>(),
        { ValueKind: JsonValueKind.Array } array => array.EnumerateArray(),
        { } single => new[] { single }
    };

    private static string Text(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : string.Empty;

    private static string? Author(JsonElement? author) => Items(author)
        .Select(entry => OneLine(entry.ValueKind == JsonValueKind.String ? entry.GetString()! : Text(entry, "name")))
        .FirstOrDefault(name => name.Length > 0);

    private static IEnumerable<string> IngredientTexts(JsonElement? lines)
    {
        // One string for the whole list: a line per ingredient.
        if (lines is { ValueKind: JsonValueKind.String } single)
        {
            return Lines(single.GetString()!);
        }

        return Items(lines)
            .Select(item => OneLine(item.ValueKind == JsonValueKind.String ? item.GetString()! : Text(item, "name")))
            .Where(line => line.Length > 0);
    }

    private static IEnumerable<string> StepTexts(JsonElement? instructions)
    {
        if (instructions is { ValueKind: JsonValueKind.String } single)
        {
            return Lines(single.GetString()!);
        }

        return Items(instructions).SelectMany(StepsOf);
    }

    private static IEnumerable<string> StepsOf(JsonElement item)
    {
        // HowToSection and ItemList hold steps; a ListItem wraps one.
        if ((Property(item, "itemListElement") ?? Property(item, "item")) is { } nested)
        {
            return Items(nested).SelectMany(StepsOf);
        }

        if (item.ValueKind == JsonValueKind.Array)
        {
            return item.EnumerateArray().SelectMany(StepsOf);
        }

        var text = OneLine(item.ValueKind == JsonValueKind.String ? item.GetString()! : Text(item, "text"));
        if (text.Length == 0)
        {
            text = OneLine(Text(item, "name"));
        }

        return text.Length > 0 ? new[] { text } : Enumerable.Empty<string>();
    }

    private static int? Servings(JsonElement? yield)
    {
        int? bare = null;
        var other = false;
        foreach (var item in Items(yield))
        {
            var text = item.ValueKind switch
            {
                JsonValueKind.String => OneLine(item.GetString()!),
                JsonValueKind.Number => item.GetRawText(),
                _ => string.Empty
            };
            if (text.Length == 0)
            {
                continue;
            }

            var match = text.Length <= 50 ? Yield.Match(text) : Match.Empty;
            var count = match.Success
                && int.TryParse(match.Groups[match.Groups[2].Success ? 2 : 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                && n is >= 1 and <= 100
                    ? n
                    : (int?)null;
            if (count != null && match.Groups[3].Success)
            {
                return count;
            }

            other |= count == null;
            bare ??= count;
        }

        // ["12", "12 штук"]: the bare number counts pieces, not servings.
        return other ? null : bare;
    }

    private static int? TotalMinutes(JsonElement recipe)
    {
        var total = Minutes(Text(recipe, "totalTime"))
            ?? (Minutes(Text(recipe, "prepTime")) ?? 0) + (Minutes(Text(recipe, "cookTime")) ?? 0);
        return total is >= 1 and <= MaxMinutes ? (int)total : null;
    }

    /// <summary>ISO 8601 duration in whole minutes; null when unreadable or zero.</summary>
    private static long? Minutes(string text)
    {
        var match = text.Length <= 40 ? Duration.Match(text.Trim()) : Match.Empty;
        if (!match.Success)
        {
            return null;
        }

        long Part(int group) => match.Groups[group].Success
            && long.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : 0;

        var minutes = Part(1) * 1440 + Part(2) * 60 + Part(3) + Part(4) / 60;
        return minutes > 0 ? minutes : null;
    }

    // ---- Text ----

    private static string OneLine(string html) => IngredientLine.SingleLine(PlainText(html));

    private static IEnumerable<string> Lines(string html) => PlainText(html)
        .Split(new[] { '\n', '\r', '\u2028', '\u2029' })
        .Select(IngredientLine.SingleLine)
        .Where(line => line.Length > 0);

    /// <summary>Entities decoded, then tags removed (with the content of script and style).</summary>
    private static string PlainText(string html)
    {
        var text = WebUtility.HtmlDecode(html);
        var result = new StringBuilder(text.Length);
        var at = 0;
        while (at < text.Length)
        {
            var open = text.IndexOf('<', at);
            if (open < 0 || open + 1 >= text.Length)
            {
                break;
            }

            result.Append(text, at, open - at);
            var next = text[open + 1];
            if (!(char.IsAsciiLetter(next) || next is '/' or '!'))
            {
                // "t < 180" is not a tag.
                result.Append('<');
                at = open + 1;
                continue;
            }

            var end = text.IndexOf('>', open + 1);
            if (end < 0)
            {
                at = open;
                break;
            }

            var nameStart = next == '/' ? open + 2 : open + 1;
            var nameEnd = nameStart;
            while (nameEnd < end && char.IsAsciiLetterOrDigit(text[nameEnd]))
            {
                nameEnd++;
            }

            var tag = text[nameStart..nameEnd].ToLowerInvariant();
            if (BlockTags.Contains(tag))
            {
                result.Append('\n');
            }

            at = next != '/' && tag is "script" or "style" ? ClosingTag(text, tag, end + 1) : end + 1;
        }

        return result.Append(text, at, text.Length - at).ToString();
    }

    private static string Cap(string text, int max, RecipeCut what, ref RecipeCut cut)
    {
        if (text.Length <= max)
        {
            return text;
        }

        cut |= what;
        var length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..length].TrimEnd();
    }
}
