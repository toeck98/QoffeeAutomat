using System.Globalization;
using System.Text;
using System.Text.Json;
using QoffeeAutomat.Contracts.Config;
using QoffeeAutomat.Ui.Components.Services;

namespace QoffeeAutomat.Ui.Components.Pages.GHelper;

/// <summary>Turns the settings of a G-Helper profile into text and back (D-057, T728).</summary>
internal static class GHelperText
{
    /// <summary>The keyboard effects that have a name; G-Helper offers those that the model has.</summary>
    public static readonly int[] KeyboardModes = [0, 1, 2, 3, 10, 20, 21, 22, 23, 24];

    /// <summary>The name of a performance mode.</summary>
    public static string PerformanceMode(Localizer texts, int mode)
    {
        return mode <= GHelperNames.MaxFirmwarePerformanceMode
            ? texts["GHelper.PerformanceMode." + Number(mode)]
            : texts.Format("GHelper.PerformanceMode.Custom", mode);
    }

    /// <summary>The name of a keyboard effect.</summary>
    public static string KeyboardMode(Localizer texts, int mode)
    {
        return Array.IndexOf(KeyboardModes, mode) >= 0
            ? texts["GHelper.Keyboard.Mode." + Number(mode)]
            : texts.Format("GHelper.Keyboard.Mode.Other", mode);
    }

    /// <summary>What a profile changes, one short text per setting.</summary>
    public static IEnumerable<string> Summary(Localizer texts, GHelperProfileDocument profile)
    {
        GHelperProfileSettings settings = profile.Settings ?? new GHelperProfileSettings();
        if (settings.PerformanceMode is { } mode)
        {
            yield return PerformanceMode(texts, mode);
        }

        if (settings.PowerLimits is { } limits)
        {
            yield return Number(limits.SustainedWatts) + " W";
        }

        if (settings.GpuMode is { } gpu)
        {
            yield return $"{texts["GHelper.GpuMode"]}: {texts["GHelper.GpuMode." + gpu]}";
        }

        if (settings.ChargeLimitPercent is { } charge)
        {
            yield return $"{texts["GHelper.ChargeLimit"]}: {Number(charge)}";
        }

        if (settings.RefreshRateHz is { } rate)
        {
            yield return $"{texts["GHelper.RefreshRate"]}: {Number(rate)}";
        }

        if (settings.KeyboardBrightness is { } brightness)
        {
            yield return $"{texts["GHelper.Keyboard.Brightness"]}: {texts["GHelper.Keyboard.Brightness." + Number(brightness)]}";
        }

        if (settings.KeyboardMode is { } effect)
        {
            yield return $"{texts["GHelper.Keyboard.Mode"]}: {KeyboardMode(texts, effect)}";
        }

        if (settings.KeyboardColor is { } color)
        {
            yield return $"{texts["GHelper.Keyboard.Color"]}: {color}";
        }

        if (settings.KeyboardSpeed is { } speed)
        {
            yield return $"{texts["GHelper.Keyboard.Speed"]}: {texts["GHelper.Keyboard.Speed." + Number(speed)]}";
        }

        if (profile.ExtraConfig is { Count: > 0 } extras)
        {
            yield return texts.Format("GHelper.Extra.Count", extras.Count);
        }
    }

    /// <summary>Writes members as indented JSON.</summary>
    public static string FormatJson(IReadOnlyDictionary<string, JsonElement> members)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach ((string name, JsonElement value) in members)
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads the JSON object that the user typed.</summary>
    /// <param name="text">The text; empty means no members.</param>
    /// <returns>The members.</returns>
    /// <exception cref="JsonException">The text is not a JSON object.</exception>
    public static IReadOnlyDictionary<string, JsonElement>? ParseJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("{ … }");
        }

        var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            members[property.Name] = property.Value.Clone();
        }

        return members.Count == 0 ? null : members;
    }

    /// <summary>A number as the value of a choice.</summary>
    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
