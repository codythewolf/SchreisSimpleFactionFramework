using System.Reflection.Emit;
using FactionFramework;
using HarmonyLib;
using Vintagestory.API.Server;

namespace SchreisSimpleFactionFramework.Tests;

internal sealed class RegisterWriteFault : IDisposable
{
    private readonly Harmony harmony = new("factionframework.test-register-write");
    private static RegisterWriteFault? active;
    private readonly Action<string, byte[]> before;
    private readonly Action<string, byte[]> after;

    internal RegisterWriteFault(Action<string, byte[]> before, Action<string, byte[]> after)
    {
        if (active != null) throw new InvalidOperationException("A register write fault is already active.");
        this.before = before;
        this.after = after;
        var register = typeof(EconomyService).Assembly.GetType("FactionFramework.WorldRegisterCommit", throwOnError: true)!;
        harmony.Patch(AccessTools.Method(register, "Store"),
            transpiler: new HarmonyMethod(typeof(RegisterWriteFault).GetMethod(nameof(InterceptRegisterWrites))!));
        active = this;
    }

    public static IEnumerable<CodeInstruction> InterceptRegisterWrites(IEnumerable<CodeInstruction> instructions)
    {
        // Intercept the actual save and restoration calls even after the engine's StoreData has been inlined.
        var store = AccessTools.Method(typeof(ISaveGame), nameof(ISaveGame.StoreData), [typeof(string), typeof(byte[])]);
        var intercept = AccessTools.Method(typeof(RegisterWriteFault), nameof(StoreWithFault));
        int replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(store))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = intercept;
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 2) throw new InvalidOperationException($"Expected candidate and restoration writes, found {replaced}.");
    }

    public static void StoreWithFault(ISaveGame save, string key, byte[] bytes)
    {
        active?.before(key, bytes);
        save.StoreData(key, bytes);
        active?.after(key, bytes);
    }

    public void Dispose()
    {
        active = null;
        harmony.UnpatchAll(harmony.Id);
    }
}
