using System.Text.Json;
using System.Text.Json.Serialization;

namespace Autofix.Application;

public static class JsonUtil
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    static JsonUtil()
    {
        Options.Converters.Add(new JsonStringEnumConverter());
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public static List<string> ToList(string? json) => Deserialize<List<string>>(json) ?? new List<string>();

    public static Dictionary<string, string> ToDictionary(string? json) =>
        Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();

    public static Dictionary<string, T> ToDictionary<T>(string? json) =>
        Deserialize<Dictionary<string, T>>(json) ?? new Dictionary<string, T>();

    public static Dictionary<string, List<string>> ToListDictionary(string? json) =>
        Deserialize<Dictionary<string, List<string>>>(json) ?? new Dictionary<string, List<string>>();
}
