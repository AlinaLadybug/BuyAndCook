using System.Text;

namespace BuyAndCook.Web.Import;

/// <summary>The part of RFC 9309 needed to ask about one path: our group or "*", longest rule wins.</summary>
internal static class RobotsRules
{
    private const string Agent = "BuyAndCook";

    public static bool Allows(string robots, string pathAndQuery)
    {
        var ours = new List<(bool Allow, string Pattern)>();
        var everyone = new List<(bool Allow, string Pattern)>();
        var named = false;
        bool forUs = false, forEveryone = false, inAgents = false;
        foreach (var raw in robots.TrimStart('\uFEFF').Split('\n', '\r'))
        {
            var line = raw.Split('#')[0];
            var colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (key == "user-agent")
            {
                if (!inAgents)
                {
                    forUs = forEveryone = false;
                    inAgents = true;
                }

                forUs |= value.Equals(Agent, StringComparison.OrdinalIgnoreCase);
                forEveryone |= value == "*";
                named |= forUs;
            }
            else if (key is "allow" or "disallow")
            {
                inAgents = false;
                if (value.Length == 0)
                {
                    continue;
                }

                var rule = (key == "allow", Pattern(value));
                if (forUs)
                {
                    ours.Add(rule);
                }

                if (forEveryone)
                {
                    everyone.Add(rule);
                }
            }
        }

        var path = Normalize(pathAndQuery);
        var best = (named ? ours : everyone)
            .Where(rule => Matches(rule.Pattern, path))
            .OrderByDescending(rule => rule.Pattern.Length)
            .ThenByDescending(rule => rule.Allow)
            .FirstOrDefault();
        return best.Pattern is null || best.Allow;
    }

    // "*" and a final "$" stay wildcards; everything between them is compared like a path.
    private static string Pattern(string value)
    {
        var anchored = value.EndsWith('$');
        var parts = (anchored ? value[..^1] : value).Split('*').Select(Normalize);
        return string.Join('*', parts) + (anchored ? "$" : "");
    }

    // RFC 9309: only escapes of unreserved characters are decoded, so "%2F" never becomes "/".
    // What a path cannot hold as it is, and a literal "*" or "$", is escaped.
    private static string Normalize(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var result = new StringBuilder(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
        {
            var value = bytes[i];
            var escaped = value == '%' && i + 2 < bytes.Length
                && char.IsAsciiHexDigit((char)bytes[i + 1]) && char.IsAsciiHexDigit((char)bytes[i + 2]);
            if (escaped)
            {
                value = Convert.ToByte(new string([(char)bytes[i + 1], (char)bytes[i + 2]]), 16);
                i += 2;
            }

            var character = (char)value;
            var plain = escaped
                ? char.IsAsciiLetterOrDigit(character) || "-._~".Contains(character)
                : character is > ' ' and < '\x7f' && !"*$%\"<>\\^`{|}".Contains(character);
            if (plain)
            {
                result.Append(character);
            }
            else
            {
                result.Append('%').Append(value.ToString("X2"));
            }
        }

        return result.ToString();
    }

    // "*" is any run of characters and a final "$" is the end. No regex: the pattern comes from a stranger.
    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var parts = (anchored ? pattern[..^1] : pattern).Split('*');
        if (!path.StartsWith(parts[0], StringComparison.Ordinal))
        {
            return false;
        }

        var at = parts[0].Length;
        if (parts.Length == 1)
        {
            return !anchored || at == path.Length;
        }

        foreach (var part in parts[1..^1])
        {
            var found = path.IndexOf(part, at, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            at = found + part.Length;
        }

        return anchored
            ? path.Length - at >= parts[^1].Length && path.EndsWith(parts[^1], StringComparison.Ordinal)
            : path.IndexOf(parts[^1], at, StringComparison.Ordinal) >= 0;
    }
}
