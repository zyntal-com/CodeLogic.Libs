using System.Text;

namespace CL.DeviceProtocols.Guides;

/// <summary>
/// A text of a guide, in English and with a key, so that an application can show it in another language:
/// <c>("learn.swipe", "Swipe the tag.")</c>. Values go in braces: <c>"Stored in slot {slot}."</c>.
/// </summary>
/// <param name="Key">The key for translations, or empty when there is none, e.g. for a text of a manufacturer.</param>
/// <param name="Template">The English text.</param>
/// <param name="Values">The values for the names in braces.</param>
public sealed record GuideText(string Key, string Template, params IReadOnlyList<(string Name, object? Value)> Values)
{
    /// <summary>The English text with its values.</summary>
    public string Text => Fill(Template);

    /// <summary>The text in another language.</summary>
    /// <param name="find">Returns the translation of a key, or null when there is none: the text is then in English.</param>
    public string Translate(Func<string, string?> find)
    {
        ArgumentNullException.ThrowIfNull(find);
        return Key.Length > 0 && find(Key) is { } translated ? Fill(translated) : Text;
    }

    /// <summary>A text with a key.</summary>
    public static implicit operator GuideText((string Key, string Text) text) => new(text.Key, text.Text);

    /// <summary>A text without a key: it is shown as it is in every language.</summary>
    public static implicit operator GuideText(string text) => new("", text);

    /// <inheritdoc/>
    public override string ToString() => Text;

    // In one pass, so that braces in a value stay as they are.
    private string Fill(string template)
    {
        if (Values.Count == 0) return template;
        var s = new StringBuilder();
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] == '{' && template.IndexOf('}', i) is > 0 and var end && Values.Where(v => v.Name == template[(i + 1)..end]).ToList() is [var (_, value), ..])
            {
                s.Append(System.Globalization.CultureInfo.InvariantCulture, $"{value}");
                i = end;
            }
            else s.Append(template[i]);
        }
        return s.ToString();
    }
}
