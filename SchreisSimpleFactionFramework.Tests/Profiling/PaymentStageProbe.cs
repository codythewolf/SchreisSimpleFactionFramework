using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace SchreisSimpleFactionFramework.Tests;

// Test-build-only call-site instrumentation. Wrappers preserve the original target/opcode.
// A call-site rewrite also covers short methods that Release would otherwise inline.
internal sealed class PaymentStageProbe : IDisposable
{
    private readonly Harmony harmony=new("ssff.opt-in.payment-stages");
    private static readonly Dictionary<(MethodInfo,short),DynamicMethod> wrappers=new();
    [ThreadStatic] private static Context? active;
    internal readonly List<string> PatchedMethods=new();
    internal readonly Dictionary<string,int> Sites=new(StringComparer.Ordinal);
    private static PaymentStageProbe? installing;
    internal PaymentStageProbe()
    {
        wrappers.Clear();installing=this;
        try
        {
            var assembly=typeof(FactionFramework.EconomyService).Assembly;
            var queue=new Queue<MethodBase>();var visited=new HashSet<MethodBase>();
            queue.Enqueue(typeof(FactionFramework.EconomyService).GetMethod("Pay")!);

            while(queue.Count>0)
            {
                var method=queue.Dequeue();
                if(!visited.Add(method)||method.ContainsGenericParameters||method.IsGenericMethod||method.GetMethodBody()==null)continue;
                var code=PatchProcessor.GetOriginalInstructions(method,(ILGenerator)null!);
                foreach(var i in code)
                    if(i.operand is MethodBase called&&called.DeclaringType?.Assembly==assembly)queue.Enqueue(called);
                if(!code.Any(i=>(i.opcode==OpCodes.Call||i.opcode==OpCodes.Callvirt)&&i.operand is MethodInfo m&&Label(m)!=null))continue;
                try { harmony.Patch(method,transpiler:new HarmonyMethod(typeof(PaymentStageProbe).GetMethod(nameof(Rewrite))!)); }
                catch(Exception ex){throw new InvalidOperationException("Cannot instrument call sites in "+method.DeclaringType?.FullName+"."+method.Name,ex);}
                PatchedMethods.Add(method.DeclaringType?.FullName+"."+method.Name);
            }
        }
        catch{harmony.UnpatchAll(harmony.Id);throw;}
        finally{installing=null;}
    }
    public static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
    {
        foreach(var instruction in instructions)
        {
            if((instruction.opcode==OpCodes.Call||instruction.opcode==OpCodes.Callvirt)&&instruction.operand is MethodInfo target&&Label(target) is string label)
            {
                var key=(target,instruction.opcode.Value);
                if(!wrappers.TryGetValue(key,out var bridge)){bridge=Bridge(target,instruction.opcode,label);wrappers.Add(key,bridge);}
                if(installing!=null)installing.Sites[label]=installing.Sites.GetValueOrDefault(label)+1;
                instruction.opcode=OpCodes.Call;instruction.operand=bridge;
            }
            yield return instruction;
        }
    }
    private static string? Label(MethodInfo method)
    {
        string type=method.DeclaringType?.Name??"",name=method.Name;
        if(method.ContainsGenericParameters||method.ReturnType.IsByRef)return null;
        if(type=="JsonSerializer"&&method.IsGenericMethod)
        {
            string model=method.GetGenericArguments()[0].Name;
            if(model is "EconomyWorldData" or "FactionWorldData")return "json."+name+"."+model;
        }
        if(type=="Encoding"&&name=="GetBytes"&&method.GetParameters() is {Length:1} p&&p[0].ParameterType==typeof(string))return "utf8.encode-text";
        if(type=="WorldRegisterSnapshot"&&name=="CopyBytes")return "restore.world-bytes";
        if(type=="JsonSize"&&name=="Bytes"&&method.IsGenericMethod)return "json.MeasureUtf8."+method.GetGenericArguments()[0].Name;
        if(type=="EconomyArchiveReceipt"&&name=="Checksum")return "proof.checksum";
        if(type=="EconomyWorldData"&&name=="Copy")return "copy.economy";
        if(type=="FactionWorldData"&&name=="Copy")return "copy.world";
        if(type=="EconomyWorldData"&&name=="Validate")return "validate.economy";
        if(type=="EconomyWorldData"&&name=="ValidateArchives")return "validate.archive-receipts";
        if(type=="EconomyWorldData"&&name=="ValidateTaxPayments")return "validate.tax-payments";
        if(type=="FactionService")return name switch
        {
            "EconomySnapshot"=>"snapshot.economy","InfluenceSnapshot"=>"snapshot.world",
            "CommitEconomy"=>"commit.economy","SaveAndActivate"=>"commit.world",
            "ValidateFactionData"=>"validate.world","ValidateEconomyOwners"=>"validate.economy-owners-size",
            "CheckAdmissionChanges"=>"domain.admission","CheckRecoveryChanges"=>"domain.recovery",
            "NormalizeRankMemberships"=>"domain.ranks","WriteAudit"=>"domain.audit",
            _=>null
        };
        if(type=="TransactionService")return name switch
        {
            "ExecuteLedgerPayment"=>"transaction.ledger-request","Execute"=>"transaction.execute",
            "Post"=>"transaction.post","AppendPosted"=>"transaction.append-posted",
            "CaptureLedgerChanges"=>"transaction.capture-deltas",_=>null
        };
        if(type=="EconomyService")return name switch
        {
            "Resolve"=>"access.resolve","TakeValue"=>"coins.debit","GiveValue"=>"coins.credit",
            "Ready"=>"access.ready",_=>null
        };
        if(type=="TransactionArchiveStore"&&name=="StampFinalization")return "transaction.finalization";
        if(type=="WorldRegisterCommit"&&name=="Store")return "publish.StoreData";
        if(type=="MembershipTaxData"&&name=="ApplyFactionChanges")return "domain.membership-tax";
        if(type=="TerritorySourceState"&&name=="Capture")return "domain.territory-source";
        if(type=="TerritoryOutboxData"&&name=="Capture")return "domain.territory-outbox";
        return null;
    }
    private static DynamicMethod Bridge(MethodInfo target,OpCode opcode,string label)
    {
        var parameters=target.GetParameters().Select(p=>p.ParameterType).ToList();
        if(!target.IsStatic)parameters.Insert(0,target.DeclaringType!);
        var bridge=new DynamicMethod("Profile_"+wrappers.Count,target.ReturnType,parameters.ToArray(),typeof(PaymentStageProbe).Module,true);
        var il=bridge.GetILGenerator();var scope=il.DeclareLocal(typeof(Frame));
        LocalBuilder? result=target.ReturnType==typeof(void)?null:il.DeclareLocal(target.ReturnType);
        il.Emit(OpCodes.Ldstr,label);il.Emit(OpCodes.Call,typeof(PaymentStageProbe).GetMethod(nameof(Enter))!);il.Emit(OpCodes.Stloc,scope);
        var end=il.BeginExceptionBlock();
        for(int i=0;i<parameters.Count;i++)il.Emit(OpCodes.Ldarg,i);
        il.Emit(opcode,target);if(result!=null)il.Emit(OpCodes.Stloc,result);il.Emit(OpCodes.Leave,end);
        il.BeginFinallyBlock();il.Emit(OpCodes.Ldloc,scope);il.Emit(OpCodes.Call,typeof(PaymentStageProbe).GetMethod(nameof(Exit))!);il.EndExceptionBlock();
        if(result!=null)il.Emit(OpCodes.Ldloc,result);il.Emit(OpCodes.Ret);return bridge;
    }
    public sealed class Frame
    {
        internal string Name="";
        internal Frame? Parent;
        internal long Started,Allocated,ChildTicks,ChildBytes;
    }
    private sealed class Context
    {
        internal Frame? Top;
        internal readonly Dictionary<string,Totals> Values=new(StringComparer.Ordinal);
    }
    private sealed class Totals
    {
        internal int Count;
        internal long InclusiveTicks,SelfTicks,InclusiveBytes,SelfBytes;
    }
    public static Frame? Enter(string name)
    {
        if(active==null)return null;
        var frame=new Frame{Name=name,Parent=active.Top};active.Top=frame;
        frame.Started=Stopwatch.GetTimestamp();frame.Allocated=GC.GetAllocatedBytesForCurrentThread();return frame;
    }
    public static void Exit(Frame? frame)
    {
        if(frame==null)return;
        long ticks=Stopwatch.GetTimestamp()-frame.Started,bytes=GC.GetAllocatedBytesForCurrentThread()-frame.Allocated;
        var context=active??throw new InvalidOperationException("Missing profiling context");
        if(context.Top!=frame)throw new InvalidOperationException("Unbalanced profiling frames");
        context.Top=frame.Parent;
        if(!context.Values.TryGetValue(frame.Name,out var totals))context.Values[frame.Name]=totals=new();
        totals.Count++;totals.InclusiveTicks+=ticks;totals.SelfTicks+=ticks-frame.ChildTicks;
        totals.InclusiveBytes+=bytes;totals.SelfBytes+=bytes-frame.ChildBytes;
        if(frame.Parent!=null){frame.Parent.ChildTicks+=ticks;frame.Parent.ChildBytes+=bytes;}
    }
    internal IReadOnlyList<StageSample> Capture(Action action)
    {
        if(active!=null)throw new InvalidOperationException("Profiling already active");
        var context=new Context();active=context;var root=Enter("payment.total");
        try{action();}
        finally{Exit(root);active=null;}
        return context.Values.Select(p=>new StageSample(p.Key,p.Value.Count,p.Value.InclusiveTicks*1000.0/Stopwatch.Frequency,
            p.Value.SelfTicks*1000.0/Stopwatch.Frequency,p.Value.InclusiveBytes,p.Value.SelfBytes)).OrderBy(p=>p.Stage).ToArray();
    }
    internal sealed record StageSample(string Stage,int Calls,double InclusiveMs,double SelfMs,long InclusiveBytes,long SelfBytes);
    public void Dispose(){harmony.UnpatchAll(harmony.Id);wrappers.Clear();}
}
