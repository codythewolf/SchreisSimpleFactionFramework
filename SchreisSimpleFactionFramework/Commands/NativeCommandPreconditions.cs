using System;
using System.Collections.Generic;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.Common;

namespace FactionFramework;

// Allow the guards to remove their own predicates without replacing vanilla
// conditions or predicates installed by another mod.
internal sealed class NativeCommandPreconditions : IDisposable
{
    private readonly List<(ChatCommandImpl Command, CommandPreconditionDelegate Check)> installed = [];
    private Action<ChatCommandImpl, CommandPreconditionDelegate>? remove;

    internal void Add(IChatCommand command, CommandPreconditionDelegate check)
    {
        if (command is not ChatCommandImpl native)
            throw new InvalidOperationException("Native command guard removal is unavailable.");
        remove ??= typeof(ChatCommandImpl).GetEvent("_precond", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetRemoveMethod(nonPublic: true)?.CreateDelegate<Action<ChatCommandImpl, CommandPreconditionDelegate>>()
            ?? throw new InvalidOperationException("Native command guard removal is unavailable.");

        command.WithPreCondition(check);
        installed.Add((native, check));
    }

    public void Dispose()
    {
        foreach (var (command, check) in installed) remove!(command, check);
        installed.Clear();
    }
}
