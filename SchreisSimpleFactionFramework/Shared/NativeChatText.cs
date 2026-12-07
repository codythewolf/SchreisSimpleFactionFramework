using System.Text.RegularExpressions;

namespace FactionFramework;

public static class NativeChatText
{
    private static readonly Regex VtmlText = new("[<>]|&(?:lt|gt|nbsp);", RegexOptions.CultureInvariant);

    public static string Escape(string text) => VtmlText.Replace(text ?? "", match => match.Value switch
    {
        "<" => "&lt;",
        ">" => "&gt;",
        // Vintage Story decodes these three entities inside a text token. A zero-width font tag
        // keeps an entity typed literally in two tokens. Plain ampersands and quotes need no escaping.
        _ => "&<font></font>" + match.Value[1..]
    });
}
