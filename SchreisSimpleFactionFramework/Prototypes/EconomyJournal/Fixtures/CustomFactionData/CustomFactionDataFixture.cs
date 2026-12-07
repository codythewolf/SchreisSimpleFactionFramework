using System.Runtime.CompilerServices;
using FactionFramework.Api;
using Vintagestory.API.Common;

public sealed class CustomFactionDataFixture : ModSystem
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public IFactionDataNamespace Connect(IFactionCustomDataApi api, int version, ModSystem? proposedSystem)
    {
        var handle = api.Register(proposedSystem ?? this, version);
        System.GC.KeepAlive(this);
        return handle;
    }
}
