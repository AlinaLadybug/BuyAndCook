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
    Steps = 64,

    /// <summary>An ingredient or a step was there but could not be read.</summary>
    Unread = 128,

    /// <summary>The page states it, but it could not be read.</summary>
    ServingsUnread = 256,
    TimeUnread = 512,
    AuthorUnread = 1024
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
    private const int TagPasses = 3;

    private static readonly JsonDocumentOptions Json = new()
    {
        MaxDepth = 64,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly string[] Wrappers = { "<!--", "-->", "<![CDATA[", "]]>", "//", "/*", "*/", ";" };
    private static readonly string[] RawText = { "script", "style", "textarea", "title" };
    private static readonly string[] BlockTags = { "br", "p", "div", "li", "ul", "ol", "tr", "h1", "h2", "h3", "h4", "h5", "h6" };

    private static readonly Regex Duration = new(
        @"^P(?:0+Y)?(?:0+M)?(?:0+W)?(?:([0-9]{1,4})D)?(?:T(?:([0-9]{1,5})H)?(?:([0-9]{1,6})M)?(?:([0-9]{1,7})(?:\.[0-9]{1,6})?S)?)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Regex Yield = new(
        @"^(?:(?:на|serves)\s+)?(\d{1,4})(?:\s*[-–—]\s*(\d{1,4}))?(\s*(?:порці[яїюй]|особ[аиу]?|осіб|люд(?:ин[аиу]|ей)|персон[аиу]?|servings?|portions?|persons?|people)\.?)?$",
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
                using var document = JsonDocument.Parse(Repair(Unwrap(block)), Json);
                foreach (var node in Recipes(document.RootElement))
                {
                    if (Candidate(node, cut) is { } draft)
                    {
                        return draft;
                    }
                }
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
            }
        }

        return null;
    }

    /// <summary>An unreadable string spoils its own recipe only.</summary>
    private static RecipeDraft? Candidate(JsonElement recipe, RecipeCut cut)
    {
        try
        {
            return Draft(recipe, cut);
        }
        // An escaped lone surrogate in a string or a key.
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static RecipeDraft? Draft(JsonElement recipe, RecipeCut cut)
    {
        var name = Cap(OneLine(Text(recipe, "name")), MaxName, RecipeCut.Name, ref cut);

        var ingredients = new List<string>();
        AddIngredients(Property(recipe, "recipeIngredient") ?? Property(recipe, "ingredients"), ingredients, ref cut);
        if (name.Length == 0 || ingredients.Count == 0)
        {
            return null;
        }

        var steps = new List<string>();
        if (Property(recipe, "recipeInstructions") is { } instructions)
        {
            // One string for all steps: a line per step.
            if (instructions.ValueKind == JsonValueKind.String)
            {
                foreach (var line in Lines(instructions.GetString()!))
                {
                    AddStep(line, steps, ref cut);
                }
            }
            else
            {
                AddSteps(instructions, steps, ref cut);
            }
        }

        var author = Author(Property(recipe, "author"));
        if (author != null)
        {
            author = Cap(author, MaxName, RecipeCut.Author, ref cut);
        }
        else if (Stated(Property(recipe, "author")))
        {
            cut |= RecipeCut.AuthorUnread;
        }

        var servings = Servings(Property(recipe, "recipeYield"));
        if (servings == null && Stated(Property(recipe, "recipeYield")))
        {
            cut |= RecipeCut.ServingsUnread;
        }

        var minutes = TotalMinutes(recipe);
        // A stated zero was read: there is just no time.
        if (minutes == null && new[] { "totalTime", "prepTime", "cookTime" }.Any(time => Stated(Property(recipe, time)) && Minutes(recipe, time) != 0))
        {
            cut |= RecipeCut.TimeUnread;
        }

        return new RecipeDraft(name, author, ingredients, steps, servings, minutes, cut);
    }

    private static bool Stated(JsonElement? element) => element is { } value && value.ValueKind switch
    {
        JsonValueKind.Null => false,
        JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
        JsonValueKind.Array => value.EnumerateArray().Any(item => Stated(item)),
        _ => true
    };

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
            SkipTag(html, ref i, out var type);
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

    /// <summary>
    /// Walks the attributes, leaves the position after the '>' and gives the value of "type".
    /// False when the tag never ends; a '>' inside a quoted value does not end it.
    /// </summary>
    private static bool SkipTag(string html, ref int i, out string? type)
    {
        type = null;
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

        if (i >= html.Length)
        {
            return false;
        }

        i++;
        return true;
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

    /// <summary>Raw line breaks and \' inside strings are common on sites; the JSON reader refuses both.</summary>
    private static string Repair(string json)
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

            if (escaped && c == '\'')
            {
                result.Length--;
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
            if (IsRecipe(Find(element, "@type")))
            {
                yield return element;
            }

            if (Find(element, "@graph") is { } graph)
            {
                foreach (var recipe in Recipes(graph))
                {
                    yield return recipe;
                }
            }
        }
    }

    private static bool IsRecipe(JsonElement? type) => Items(type).Any(item =>
    {
        try
        {
            return item.ValueKind == JsonValueKind.String
                && item.GetString()!.Split('/', ':')[^1].Equals("Recipe", StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    });

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    /// <summary>Property for the search outside a candidate: a lone surrogate in a key must not throw.</summary>
    private static JsonElement? Find(JsonElement element, string name)
    {
        try
        {
            return Property(element, name);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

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

    /// <summary>Strings, arrays, ItemList wrappers, {text} and PropertyValue {name, value, unitText}.</summary>
    private static void AddIngredients(JsonElement? element, List<string> into, ref RecipeCut cut, bool join = false)
    {
        if (element is not { } item || item.ValueKind == JsonValueKind.Null || cut.HasFlag(RecipeCut.Ingredients))
        {
            return;
        }

        switch (item.ValueKind)
        {
            case JsonValueKind.String:
                AddLines(Joined(item.GetString()!, join), into, ref cut);
                break;
            case JsonValueKind.Array:
                // In a real list a line break inside an item is only indentation; <br> and <li> still split.
                var list = item.EnumerateArray().Count(child => child.ValueKind == JsonValueKind.Object
                    || child.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(child.GetString())) > 1;
                foreach (var child in item.EnumerateArray())
                {
                    AddIngredients(child, into, ref cut, list);
                }

                break;
            case JsonValueKind.Object:
                // A wrapper often repeats its ingredient as "text": the nested one counts.
                var before = into.Count;
                var nested = Nested(item);
                AddIngredients(nested, into, ref cut, join);
                if (into.Count > before)
                {
                    break;
                }

                var text = Text(item, "text");
                if (OneLine(text).Length > 0)
                {
                    AddLines(Joined(text, join), into, ref cut);
                }
                else if (nested == null)
                {
                    AddPropertyValue(item, into, ref cut);
                }

                break;
            default:
                cut |= RecipeCut.Unread;
                break;
        }
    }

    private static string Joined(string text, bool join) => join ? text.ReplaceLineEndings(" ") : text;

    /// <summary>itemListElement or item, unless it is null or an empty array.</summary>
    private static JsonElement? Nested(JsonElement item) => new[] { Property(item, "itemListElement"), Property(item, "item") }
        .FirstOrDefault(value => value is { ValueKind: not JsonValueKind.Null } found
            && !(found.ValueKind == JsonValueKind.Array && found.GetArrayLength() == 0));

    private static void AddPropertyValue(JsonElement item, List<string> into, ref RecipeCut cut)
    {
        var value = Property(item, "value") switch
        {
            { ValueKind: JsonValueKind.Number } number => number.GetRawText(),
            _ => Text(item, "value")
        };
        var unit = Text(item, "unitText");
        var text = OneLine($"{Text(item, "name")} {value} {unit}");

        // An amount this does not read: the line is kept, but it is not the whole of it.
        if (text.Length == 0 || Property(item, "minValue") != null || Property(item, "maxValue") != null
            || (unit.Length == 0 && Property(item, "unitCode") != null)
            || (value.Length == 0 && Property(item, "value") != null))
        {
            cut |= RecipeCut.Unread;
        }

        if (text.Length > 0)
        {
            AddIngredient(text, into, ref cut);
        }
    }

    private static void AddLines(string html, List<string> into, ref RecipeCut cut)
    {
        foreach (var line in Lines(html))
        {
            AddIngredient(line, into, ref cut);
        }
    }

    private static void AddIngredient(string line, List<string> into, ref RecipeCut cut)
    {
        if (into.Count == MaxIngredients)
        {
            cut |= RecipeCut.Ingredients;
            return;
        }

        into.Add(Cap(line, MaxIngredient, RecipeCut.IngredientText, ref cut));
    }

    /// <summary>HowToStep, HowToSection and ItemList with nested steps, ListItem, strings and arrays.</summary>
    private static void AddSteps(JsonElement item, List<string> into, ref RecipeCut cut)
    {
        if (item.ValueKind == JsonValueKind.Null || cut.HasFlag(RecipeCut.Steps))
        {
            return;
        }

        if (item.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in item.EnumerateArray())
            {
                AddSteps(child, into, ref cut);
            }

            return;
        }

        if (item.ValueKind is not (JsonValueKind.String or JsonValueKind.Object))
        {
            cut |= RecipeCut.Unread;
            return;
        }

        if (item.ValueKind == JsonValueKind.String)
        {
            var line = OneLine(item.GetString()!);
            if (line.Length > 0)
            {
                AddStep(line, into, ref cut);
            }

            return;
        }

        var text = OneLine(Text(item, "text"));
        if (text.Length > 0)
        {
            AddStep(text, into, ref cut);
        }

        var nested = Property(item, "itemListElement") ?? Property(item, "item");
        // A ListItem may only point at its step.
        if (nested is { ValueKind: JsonValueKind.String } link && IsLink(link.GetString()!))
        {
            nested = null;
        }

        var count = into.Count;
        if (nested is { } children)
        {
            AddSteps(children, into, ref cut);
        }

        if (text.Length == 0 && into.Count == count)
        {
            // The name of an empty section is a title, not a step.
            var name = Property(item, "itemListElement") == null ? OneLine(Text(item, "name")) : string.Empty;
            if (name.Length > 0)
            {
                AddStep(name, into, ref cut);
            }
            else if (Property(item, "itemListElement") is not { ValueKind: JsonValueKind.Array } empty || empty.GetArrayLength() > 0)
            {
                cut |= RecipeCut.Unread;
            }
        }
    }

    private static bool IsLink(string text) =>
        text.StartsWith('#') || text.StartsWith('/')
        || text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static void AddStep(string step, List<string> into, ref RecipeCut cut)
    {
        if (into.Count == MaxSteps)
        {
            cut |= RecipeCut.Steps;
            return;
        }

        into.Add(Cap(step, MaxStep, RecipeCut.StepText, ref cut));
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

    /// <summary>totalTime, else prepTime + cookTime; null when a time that is needed cannot be read.</summary>
    private static int? TotalMinutes(JsonElement recipe)
    {
        var total = Minutes(recipe, "totalTime");
        if (total == 0)
        {
            total = Minutes(recipe, "prepTime") + Minutes(recipe, "cookTime");
        }

        return total is >= 1 and <= MaxMinutes ? (int)total : null;
    }

    /// <summary>An ISO 8601 duration in whole minutes; 0 when absent, null when unreadable.</summary>
    private static long? Minutes(JsonElement recipe, string name)
    {
        if (Property(recipe, name) is not { } value || value.ValueKind == JsonValueKind.Null)
        {
            return 0;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()!.Trim();
        if (text.Length == 0)
        {
            return 0;
        }

        var match = text.Length <= 40 ? Duration.Match(text) : Match.Empty;
        if (!match.Success)
        {
            return null;
        }

        // A number too long for a long is unreadable, not zero.
        long? Part(int group) => !match.Groups[group].Success ? 0
            : long.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : null;

        return Part(1) * 1440 + Part(2) * 60 + Part(3) + Part(4) / 60;
    }

    // ---- Text ----

    private static string OneLine(string html) => IngredientLine.SingleLine(PlainText(html));

    private static IEnumerable<string> Lines(string html) => PlainText(html)
        .Split(new[] { '\n', '\r', '\u2028', '\u2029' })
        .Select(IngredientLine.SingleLine)
        .Where(line => line.Length > 0);

    /// <summary>Entities decoded, then tags removed until none is left (a few passes at most).</summary>
    private static string PlainText(string html)
    {
        var text = WebUtility.HtmlDecode(html);
        for (var pass = 0; pass < TagPasses; pass++)
        {
            var stripped = StripTags(text);
            if (stripped == text)
            {
                break;
            }

            text = stripped;
        }

        return text;
    }

    /// <summary>Removes tags and comments, with the content of script and style.</summary>
    private static string StripTags(string text)
    {
        var result = new StringBuilder(text.Length);
        var at = 0;

        // A closing tag that was not found once is not there for a later opener either.
        bool noScriptEnd = false, noStyleEnd = false;
        while (at < text.Length)
        {
            var open = text.IndexOf('<', at);
            if (open < 0 || open + 1 >= text.Length)
            {
                break;
            }

            result.Append(text, at, open - at);
            at = open;
            var next = text[open + 1];
            if (!(char.IsAsciiLetter(next) || next is '/' or '!'))
            {
                // "t < 180" is not a tag.
                result.Append('<');
                at = open + 1;
                continue;
            }

            var nameStart = next == '/' ? open + 2 : open + 1;
            var i = nameStart;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('/' or '>' or '<'))
            {
                i++;
            }

            var tag = text[nameStart..i].ToLowerInvariant();
            if (next == '!')
            {
                var comment = string.CompareOrdinal(text, open, "<!--", 0, 4) == 0;
                var end = text.IndexOf(comment ? "-->" : ">", open + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    break;
                }

                at = end + (comment ? 3 : 1);
                continue;
            }

            // A tag that never ends is text; stopping here keeps the pass linear.
            if (!SkipTag(text, ref i, out _))
            {
                break;
            }

            if (BlockTags.Contains(tag))
            {
                result.Append('\n');
            }

            // Without a closing tag only the tag goes: the rest of the line must not vanish.
            var close = text.Length;
            if (next != '/' && (tag == "script" && !noScriptEnd || tag == "style" && !noStyleEnd))
            {
                close = ClosingTag(text, tag, i);
                noScriptEnd |= tag == "script" && close == text.Length;
                noStyleEnd |= tag == "style" && close == text.Length;
            }

            at = close < text.Length ? close : i;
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
