using System.Text.Json;
using Autofix.Application;

namespace Autofix.Infrastructure;

public sealed class EnvironmentSecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _values;

    public EnvironmentSecretStore()
    {
        _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var json = Environment.GetEnvironmentVariable("AUTOFIX_SECRETS");
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (parsed is not null)
                {
                    foreach (var pair in parsed)
                    {
                        _values[pair.Key] = pair.Value;
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed AUTOFIX_SECRETS; individual env vars still work.
            }
        }
    }

    public string? Get(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        if (_values.TryGetValue(reference, out var direct))
        {
            return direct;
        }

        var name = reference;
        if (name.StartsWith("secret:", StringComparison.OrdinalIgnoreCase))
        {
            name = name["secret:".Length..];
        }
        else if (name.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
        {
            name = name["env:".Length..];
        }

        if (_values.TryGetValue(name, out var byName))
        {
            return byName;
        }

        var normalized = Normalize(name);
        foreach (var candidate in new[]
                 {
                     $"AUTOFIX_SECRET_{normalized}",
                     $"AUTOFIX_{normalized}",
                     normalized
                 })
        {
            var value = Environment.GetEnvironmentVariable(candidate);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        // A raw token in configuration is accepted for local development only.
        if (reference.StartsWith("glpat-", StringComparison.Ordinal))
        {
            return reference;
        }

        return null;
    }

    private static string Normalize(string value)
    {
        var chars = value.ToUpperInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '_')
            .ToArray();
        return new string(chars).Trim('_');
    }
}
