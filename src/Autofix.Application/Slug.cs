using System.Text;
using System.Text.RegularExpressions;

namespace Autofix.Application;

public static class Slug
{
    private static readonly Regex Invalid = new("[^a-z0-9]+", RegexOptions.Compiled);

    public static string From(string? value, int maxLength = 40)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "task";
        }

        var normalized = value.ToLowerInvariant();
        var builder = new StringBuilder();
        foreach (var ch in normalized)
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(ch);
            }
            else if (ch is ' ' or '-' or '_' or '/' or '.' or ':' or '，' or '。' or '、')
            {
                builder.Append('-');
            }
        }

        var slug = Invalid.Replace(builder.ToString(), "-").Trim('-');
        if (slug.Length > maxLength)
        {
            slug = slug[..maxLength].Trim('-');
        }

        return string.IsNullOrWhiteSpace(slug) ? "task" : slug;
    }
}
