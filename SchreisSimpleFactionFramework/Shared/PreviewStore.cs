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

    internal static string Code(string token) => RecordAlias.Format(RecordAlias.Confirmation, token);

    internal static bool MatchesCode(string token, string code)
        => string.Equals(Code(token), code, StringComparison.OrdinalIgnoreCase);

    internal static string Prompt(string command, string token, string? namedArguments = null, string lifetime = "60 seconds")
        => $"\nConfirm within {lifetime} by typing: {command}{(namedArguments == null ? "" : namedArguments + " ")}{Code(token)}"
            + $"\nFull-token confirmation:\n{command}{token}";
}

// Each operation owns a store and decides when a matched preview is consumed.
internal sealed class PreviewStore<T>(Func<T, DateTimeOffset> expires, Func<T, string>? token = null,
    Func<T, string>? owner = null) where T : class
{
    private readonly Dictionary<string, T> entries = new(StringComparer.Ordinal);

    internal int Count => entries.Count;
    internal T this[string key] { get => entries[key]; set => entries[key] = value; }

    internal bool TryGetValue(string key, [NotNullWhen(true)] out T? preview) => entries.TryGetValue(key, out preview);
    internal T? Find(Func<T, bool> match) => entries.Values.FirstOrDefault(match);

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

    internal string? ResolveCode(string code, DateTimeOffset now, Func<T, bool> allowed)
    {
        if (!RecordAlias.IsAlias(RecordAlias.Confirmation, code)) return null;
        string id = RecordAlias.Resolve(RecordAlias.Confirmation, code, entries
            .Where(pair => !PreviewConfirmation.IsExpired(expires(pair.Value), now) && allowed(pair.Value))
            .Select(pair => token?.Invoke(pair.Value) ?? pair.Key));
        return id == code ? null : id;
    }

    internal bool TryMatchShort(string key, string confirmation, string actor, DateTimeOffset now,
        [NotNullWhen(true)] out T? preview)
    {
        if (entries.TryGetValue(key, out var entry))
        {
            string id = token?.Invoke(entry) ?? key;
            if (PreviewConfirmation.MatchesCode(id, confirmation)) confirmation = id;
        }
        return TryMatch(key, confirmation, actor, now, out preview);
    }
}
