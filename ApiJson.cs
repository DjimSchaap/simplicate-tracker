using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace SimplicateTracker
{
    // Both APIs use dictionaries, lists and CLR scalars, including type checks on release metadata.
    internal static class ApiJson
    {
        internal static IDictionary<string, object> ParseObject(string json, int maxLength, int maxDepth = 100)
        {
            if (json.Length > maxLength)
                throw new JsonException("The response exceeds the allowed size.");

            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = maxDepth });
            return ReadValue(document.RootElement) as IDictionary<string, object>;
        }

        private static object ReadValue(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var fields = new Dictionary<string, object>();
                    foreach (var field in element.EnumerateObject())
                        fields[field.Name] = ReadValue(field.Value);
                    return fields;
                case JsonValueKind.Array:
                    return element.EnumerateArray().Select(ReadValue).ToArray();
                case JsonValueKind.String:
                    return element.GetString();
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return element.GetBoolean();
                case JsonValueKind.Number:
                    if (element.TryGetInt32(out int integer))
                        return integer;
                    if (element.TryGetInt64(out long largeInteger))
                        return largeInteger;
                    if (element.TryGetDecimal(out decimal number))
                        return number;
                    return element.GetDouble();
                default:
                    return null;
            }
        }
    }
}
