using System.Runtime.CompilerServices;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

internal static class AtlasEconomyFixture
{
    [ModuleInitializer]
    internal static void SelectLegacyBackend()
    {
        // These fixtures exercise the legacy services. The packaged journal tests use a separate assembly.
        const string backend = "SSFF_ECONOMY_BACKEND";
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(backend)))
            Environment.SetEnvironmentVariable(backend, "legacy");
    }
}
