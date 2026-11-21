using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace FactionFramework;

internal static class PreviewConfirmation
{
    internal static string NewToken() => Guid.NewGuid().ToString("N");

    internal static bool IsExpired(DateTimeOffset expires, DateTimeOffset now) => expires <= now;

    internal static bool Matches(string expected, string supplied, DateTimeOffset expires, DateTimeOffset now)
        => string.Equals(expected, supplied, StringComparison.Ordinal) && !IsExpired(expires, now);
}

// Each operation owns a store and decides when a matched preview is consumed.
internal sealed class PreviewStore<T>(Func<T, DateTimeOffset> expires, Func<T, string>? token = null,
    Func<T, string>? owner = null) where T : class
{
    private readonly Dictionary<string, T> entries = new(StringComparer.Ordinal);

    internal int Count => entries.Count;
    internal T this[string key] { get => entries[key]; set => entries[key] = value; }

    internal bool TryGetValue(string key, [NotNullWhen(true)] out T? preview) => entries.TryGetValue(key, out preview);

    internal bool TryMatch(string key, string confirmation, string actor, DateTimeOffset now,
        [NotNullWhen(true)] out T? preview)
    {
        if (entries.TryGetValue(key, out var entry)
            && string.Equals(owner?.Invoke(entry) ?? key, actor, StringComparison.Ordinal)
            && PreviewConfirmation.Matches(token?.Invoke(entry) ?? key, confirmation, expires(entry), now))
        {
            preview = entry;
            return true;
        }
        preview = null;
        return false;
    }

    internal void Prune(DateTimeOffset now) => RemoveWhere(preview => PreviewConfirmation.IsExpired(expires(preview), now));

    internal void RemoveWhere(Func<T, bool> matches)
    {
        foreach (string key in entries.Where(pair => matches(pair.Value)).Select(pair => pair.Key).ToArray())
            entries.Remove(key);
    }

    internal bool Remove(string key) => entries.Remove(key);
    internal void Clear() => entries.Clear();
}
