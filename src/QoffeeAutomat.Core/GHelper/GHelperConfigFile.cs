using System.Text.Json;

namespace QoffeeAutomat.Core.GHelper;

/// <summary>
/// Reads and merges the configuration file of G-Helper: one flat JSON object. The merge keeps every member that is not changed, also those that
/// QoffeeAutomat does not know, with its exact value and in its place.
/// </summary>
public static class GHelperConfigFile
{
    /// <summary>The largest file that is read.</summary>
    public const int MaxBytes = 1024 * 1024;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>Reads the members of the file.</summary>
    /// <param name="content">The bytes of the file.</param>
    /// <returns>The members in the order of the file.</returns>
    /// <exception cref="JsonException">The file is not a JSON object.</exception>
    public static IReadOnlyDictionary<string, JsonElement> Parse(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith(Utf8Bom))
        {
            content = content[Utf8Bom.Length..];
        }

        using JsonDocument document = JsonDocument.Parse(
            content.ToArray(),
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The file does not contain a JSON object.");
        }

        var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            members[property.Name] = property.Value.Clone();
        }

        return members;
    }

    /// <summary>Sets members and keeps all others.</summary>
    /// <param name="current">The members of the file.</param>
    /// <param name="changes">The members to set; the value null removes a member.</param>
    /// <returns>The new content of the file.</returns>
    public static byte[] Merge(IReadOnlyDictionary<string, JsonElement> current, IReadOnlyDictionary<string, JsonElement> changes)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(changes);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach ((string name, JsonElement value) in current)
            {
                Write(writer, name, changes.TryGetValue(name, out JsonElement changed) ? changed : value, isChange: changes.ContainsKey(name));
            }

            foreach ((string name, JsonElement value) in changes)
            {
                if (!current.ContainsKey(name))
                {
                    Write(writer, name, value, isChange: true);
                }
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void Write(Utf8JsonWriter writer, string name, JsonElement value, bool isChange)
    {
        if (isChange && value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return;
        }

        writer.WritePropertyName(name);
        value.WriteTo(writer);
    }
}
