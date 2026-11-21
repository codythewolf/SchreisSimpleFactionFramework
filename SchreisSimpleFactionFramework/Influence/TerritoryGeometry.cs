using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactionFramework;

public readonly record struct TerritoryRectangle(int MinX, int MinZ, int MaxX, int MaxZ)
{
    [JsonIgnore] public long Area => checked(((long)MaxX - MinX + 1) * ((long)MaxZ - MinZ + 1));
    public static TerritoryRectangle From(ParcelSubplot p) => new(p.MinX, p.MinZ, p.MaxX, p.MaxZ);
    public static TerritoryRectangle From(InfluenceRecord r) => new(checked(r.X - r.Reach), checked(r.Z - r.Reach), checked(r.X + r.Reach - 1), checked(r.Z + r.Reach - 1));
    public bool Contains(int x, int z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
    public void Validate()
    { if (MinX < 0 || MinZ < 0 || MaxX < MinX || MaxZ < MinZ) throw new InvalidOperationException("Invalid territorial rectangle."); }
}

// Sweep rectangle edges, never individual world blocks. Canonical output ignores input ordering/partitioning.
public static class TerritoryGeometry
{
    public const int MaximumRectangles = 100000;
    private const long MaximumWork = 10000000;
    private enum Operation { Union, Intersection, Difference }
    private readonly record struct Edge(long X, long Low, long High, int Channel, int Delta);
    public static List<TerritoryRectangle> Union(IEnumerable<TerritoryRectangle> a) => Combine(a, Array.Empty<TerritoryRectangle>(), Operation.Union);
    public static List<TerritoryRectangle> Intersect(IEnumerable<TerritoryRectangle> a, IEnumerable<TerritoryRectangle> b) => Combine(a, b, Operation.Intersection);
    public static List<TerritoryRectangle> Subtract(IEnumerable<TerritoryRectangle> a, IEnumerable<TerritoryRectangle> b) => Combine(a, b, Operation.Difference);
    public static long Area(IEnumerable<TerritoryRectangle> a) => Union(a).Aggregate(0L, (sum, r) => checked(sum + r.Area));
    public static string Fingerprint(IEnumerable<TerritoryRectangle> a) => JsonSerializer.Serialize(Union(a));

    private sealed class Sweep
    {
        public readonly long[] Z;
        private readonly int[] a, b;
        private readonly bool[] anyA, anyB;
        private long work;
        public Sweep(long[] z) { Z = z; int n = checked(z.Length * 4); a = new int[n]; b = new int[n]; anyA = new bool[n]; anyB = new bool[n]; }
        private void Work() { if (++work > MaximumWork) throw new InvalidOperationException("Territorial geometry exceeds the computation safeguard; simplify the boundaries."); }
        public void Update(int low, int high, int channel, int delta) => Update(1, 0, Z.Length - 1, low, high, channel, delta);
        private void Update(int node, int left, int right, int low, int high, int channel, int delta)
        {
            Work();
            if (low <= left && right <= high)
            {
                var values = channel == 0 ? a : b;
                values[node] = checked(values[node] + delta);
                if (values[node] < 0) throw new InvalidOperationException("Unbalanced territorial sweep.");
            }
            else
            {
                int mid = (left + right) / 2;
                if (low < mid) Update(node * 2, left, mid, low, high, channel, delta);
                if (high > mid) Update(node * 2 + 1, mid, right, low, high, channel, delta);
            }
            anyA[node] = a[node] > 0 || right - left > 1 && (anyA[node * 2] || anyA[node * 2 + 1]);
            anyB[node] = b[node] > 0 || right - left > 1 && (anyB[node * 2] || anyB[node * 2 + 1]);
        }
        public List<(long Low, long High)> Covered(Operation operation)
        { var result = new List<(long Low, long High)>(); Collect(1, 0, Z.Length - 1, false, false, operation, result); return result; }
        private void Collect(int node, int left, int right, bool parentA, bool parentB, Operation operation, List<(long Low, long High)> result)
        {
            Work(); bool fullA = parentA || a[node] > 0, fullB = parentB || b[node] > 0;
            bool existsA = fullA || anyA[node], existsB = fullB || anyB[node];
            bool fill = operation switch { Operation.Union => fullA || fullB, Operation.Intersection => fullA && fullB, _ => fullA && !existsB };
            bool empty = operation switch { Operation.Union => !existsA && !existsB, Operation.Intersection => !existsA || !existsB, _ => !existsA || fullB };
            if (empty) return;
            if (fill)
            {
                if (result.Count > 0 && result[^1].High == Z[left]) result[^1] = (result[^1].Low, Z[right]);
                else result.Add((Z[left], Z[right]));
                return;
            }
            if (right - left <= 1) throw new InvalidOperationException("Inconsistent territorial coverage.");
            int mid = (left + right) / 2;
            Collect(node * 2, left, mid, fullA, fullB, operation, result);
            Collect(node * 2 + 1, mid, right, fullA, fullB, operation, result);
        }
    }
    private static List<TerritoryRectangle> Combine(IEnumerable<TerritoryRectangle> first, IEnumerable<TerritoryRectangle> second, Operation operation)
    {
        var edges = new List<Edge>();
        void Add(IEnumerable<TerritoryRectangle> input, int channel)
        {
            foreach (var r in input)
            {
                r.Validate();
                if (edges.Count / 2 >= MaximumRectangles) throw new InvalidOperationException("Too many territorial rectangles.");
                edges.Add(new(r.MinX, r.MinZ, (long)r.MaxZ + 1, channel, 1)); edges.Add(new((long)r.MaxX + 1, r.MinZ, (long)r.MaxZ + 1, channel, -1));
            }
        }
        Add(first, 0); Add(second, 1);
        if (edges.Count == 0) return new();
        var z = edges.SelectMany(e => new[] { e.Low, e.High }).Distinct().OrderBy(v => v).ToArray();
        var indices = z.Select((value, index) => (value, index)).ToDictionary(p => p.value, p => p.index);
        var sweep = new Sweep(z); var groups = edges.GroupBy(e => e.X).OrderBy(g => g.Key).ToArray();
        var previous = new Dictionary<(long Low, long High), TerritoryRectangle>(); var finished = new List<TerritoryRectangle>();
        for (int i = 0; i < groups.Length - 1; i++)
        {
            foreach (var edge in groups[i]) sweep.Update(indices[edge.Low], indices[edge.High], edge.Channel, edge.Delta);
            var current = new Dictionary<(long Low, long High), TerritoryRectangle>();
            foreach (var interval in sweep.Covered(operation))
            {
                var rect = new TerritoryRectangle(checked((int)groups[i].Key), checked((int)interval.Low), checked((int)(groups[i + 1].Key - 1)), checked((int)(interval.High - 1)));
                if (previous.TryGetValue(interval, out var old)) rect = rect with { MinX = old.MinX };
                current.Add(interval, rect);
            }
            foreach (var old in previous) if (!current.ContainsKey(old.Key)) finished.Add(old.Value);
            if (finished.Count + current.Count > MaximumRectangles) throw new InvalidOperationException("Territorial geometry exceeds the fragment safeguard.");
            previous = current;
        }
        finished.AddRange(previous.Values);
        return finished.OrderBy(r => r.MinX).ThenBy(r => r.MinZ).ThenBy(r => r.MaxX).ThenBy(r => r.MaxZ).ToList();
    }
}
