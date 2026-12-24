using System.Text.Json;

namespace Fth.Core;

internal static class StrictJson
{
    internal static JsonDocument Parse(string json)
    {
        try
        {
            var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 48 });
            try
            {
                ValidateUniqueProperties(document.RootElement);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }
        // An unpaired surrogate fails when its value is read, rather than during parsing.
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new CoreException(ErrorCode.JSON_INVALID);
        }
    }

    private static void ValidateUniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new CoreException(ErrorCode.JSON_DUPLICATE, property.Name);
                ValidateUniqueProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var valueElement in element.EnumerateArray())
                ValidateUniqueProperties(valueElement);
        else if (element.ValueKind == JsonValueKind.String)
            element.GetString();
    }

    internal static void ValidateFields(JsonElement element, string allowed, string required = "")
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new CoreException(ErrorCode.JSON_TYPE, "object");
        var names = allowed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var property in element.EnumerateObject())
            if (!names.Contains(property.Name))
                throw new CoreException(ErrorCode.JSON_FIELD, property.Name);
        foreach (var premise in required.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!element.TryGetProperty(premise, out _))
                throw new CoreException(ErrorCode.JSON_FIELD, premise);
    }

    internal static string ReadString(JsonElement element, string name, bool optional = false)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new CoreException(ErrorCode.JSON_TYPE, "object");
        if (!element.TryGetProperty(name, out var valueElement) && optional)
            return "";
        if (valueElement.ValueKind != JsonValueKind.String)
            throw new CoreException(ErrorCode.JSON_TYPE, name);
        var value = valueElement.GetString()!;
        if (string.IsNullOrWhiteSpace(value) && !optional)
            throw new CoreException(ErrorCode.JSON_TYPE, name);
        return value;
    }

    internal static long ReadLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name,
            out var valueElement) || valueElement.ValueKind != JsonValueKind.Number || !valueElement.TryGetInt64(out var number))
            throw new CoreException(ErrorCode.JSON_TYPE, name);
        return number;
    }

    internal static List<string> ReadStrings(JsonElement element, string name, bool optional = false)
    {
        if (!element.TryGetProperty(name, out var valueElement) && optional)
            return [];
        if (valueElement.ValueKind != JsonValueKind.Array)
            throw new CoreException(ErrorCode.JSON_TYPE, name);
        var result = new List<string>();
        foreach (var item in valueElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                throw new CoreException(ErrorCode.JSON_TYPE, name);
            result.Add(item.GetString()!);
        }

        if (result.Distinct().Count() != result.Count)
            throw new CoreException(ErrorCode.JSON_TYPE, name);
        return result;
    }
}
