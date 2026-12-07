using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.Common;

namespace FactionFramework;

// IChatCommandApi has no removal method in Vintage Story 1.22.7. Resolve the
// native counterpart before creating any roots that may need to be removed.
internal sealed class ServerCommandScope : IDisposable
{
    private readonly IChatCommandApi commands;
    private readonly Action<string> unregister;
    private readonly HashSet<IChatCommand> ownedRoots = new(ReferenceEqualityComparer.Instance);

    internal ServerCommandScope(IChatCommandApi commands)
    {
        this.commands = commands;
        var remove = typeof(ChatCommandApi).GetMethod("UnregisterCommand", BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(string)], null);
        if (commands is not ChatCommandApi native || remove == null)
            throw new InvalidOperationException("Native command removal is unavailable. Journal commands were not registered.");
        unregister = remove.CreateDelegate<Action<string>>(native);
    }

    internal IChatCommand CreateRoot(string name, string[] aliases)
    {
        if (commands.Any(entry => string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase)
            || aliases.Contains(entry.Key, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Journal command '/{name}' or one of its aliases is already registered.");
        var root = commands.Create(name);
        ownedRoots.Add(root);
        return root;
    }

    public void Dispose()
    {
        // Root aliases are separate dictionary keys pointing at the same command.
        var keys = commands.Where(entry => ownedRoots.Contains(entry.Value)).Select(entry => entry.Key).ToArray();
        foreach (string key in keys) unregister(key);
        ownedRoots.Clear();
    }
}
