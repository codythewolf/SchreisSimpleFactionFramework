using System.Reflection;
using FactionFramework;
using HarmonyLib;

namespace SchreisSimpleFactionFramework.Tests;

// Structural counters run separately from latency sampling, so Harmony instrumentation is excluded.
internal sealed class ProfileCounters : IDisposable
{
    private readonly Harmony harmony = new("ssff.opt-in-profiling.counters");
    [ThreadStatic] private static Dictionary<string,long>? counts;
    internal ProfileCounters()
    {
        foreach(var method in new[]{
            typeof(WorldRegisterCommit).GetMethod("Store",BindingFlags.Static|BindingFlags.NonPublic)!})
            harmony.Patch(method,prefix:new HarmonyMethod(typeof(ProfileCounters).GetMethod(nameof(Count))!));
    }
    public static void Count(MethodBase __originalMethod,object[] __args)
    {
        if(counts==null)return;
        string key=__originalMethod.DeclaringType!.Name+"."+__originalMethod.Name;
        counts[key]=counts.GetValueOrDefault(key)+1;
        if(__originalMethod.DeclaringType==typeof(WorldRegisterCommit))counts["CandidateBytes"]=counts.GetValueOrDefault("CandidateBytes")+((byte[])__args[2]).Length;
    }
    internal Dictionary<string,long> Capture(Action action)
    {
        counts=new();try{action();return new(counts);}finally{counts=null;}
    }
    public void Dispose()=>harmony.UnpatchAll(harmony.Id);
}
