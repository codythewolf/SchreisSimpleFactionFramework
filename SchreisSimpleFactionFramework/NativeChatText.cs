using System.Security;

namespace FactionFramework;

public static class NativeChatText
{
    // Plain VTML text needs markup escaping, but the client displays XML quote entities literally.
    // Quotes are safe here because this helper never places text inside a tag or attribute.
    public static string Escape(string text) => (SecurityElement.Escape(text) ?? "")
        .Replace("&apos;", "'").Replace("&quot;", "\"");
}
