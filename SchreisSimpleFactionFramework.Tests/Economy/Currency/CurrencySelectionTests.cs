using FactionFramework;
using Xunit;

namespace SchreisSimpleFactionFramework.Tests;

public sealed class CurrencySelectionTests
{
    [Fact]
    public void HighestFirstSelectionMatchesExhaustiveSmallWalletsIncludingEqualDenominations()
    {
        long[][] catalogues = [[7, 5, 3], [8, 3, 1], [5, 5, 1], [6, 4, 2]];
        foreach (var values in catalogues)
        for (int a = 0; a <= 3; a++)
        for (int b = 0; b <= 3; b++)
        for (int c = 0; c <= 3; c++)
        {
            long[] wallet = [a, b, c];
            long total = a * values[0] + b * values[1] + c * values[2];
            // Descending enumeration puts the preferred exact combination first.
            var exact = new Dictionary<long, long[]>();
            for (int x = a; x >= 0; x--)
            for (int y = b; y >= 0; y--)
            for (int z = c; z >= 0; z--)
                exact.TryAdd(x * values[0] + y * values[1] + z * values[2], [x, y, z]);

            for (long price = 1; price <= total; price++)
            {
                var result = CurrencyMath.Select(values, wallet, price);
                if (!exact.TryGetValue(price, out var expected))
                {
                    expected = new long[3];
                    long paid = 0;
                    for (int i = 0; i < wallet.Length; i++)
                        while (expected[i] < wallet[i] && paid < price)
                        {
                            expected[i]++;
                            paid += values[i];
                        }
                }
                Assert.Equal(expected, result.Counts);
                Assert.Equal(values.Zip(result.Counts, (v, n) => v * n).Sum(), result.Paid);
                Assert.Equal(price, result.Paid - result.Change);
            }
        }
    }

    [Fact]
    public void DeepCatalogueAndExhaustedSearchBothRetainValue()
    {
        var large = Enumerable.Repeat(1L, 50_000).ToArray();
        var exact = CurrencyMath.Select(large, large, large.Length);
        Assert.Equal(large, exact.Counts);
        Assert.Equal(0, exact.Change);
        var fallback = CurrencyMath.Select([3, 3, 1], [100_000, 100_000, 0], 300_001);
        Assert.Equal(new long[] { 100_000, 1, 0 }, fallback.Counts);
        Assert.Equal(2, fallback.Change);
    }
}
