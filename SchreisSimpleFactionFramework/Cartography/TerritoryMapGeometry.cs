using System;
using System.Collections.Generic;
using System.Linq;
using ProtoBuf;

namespace FactionFramework;

internal enum TerritoryMapKind { Parcels, Influence }

[ProtoContract]
internal struct TerritoryMapRectangle(int minX, int minZ, int maxX, int maxZ)
{
    [ProtoMember(1)] public int MinX { get; set; } = minX;
    [ProtoMember(2)] public int MinZ { get; set; } = minZ;
    [ProtoMember(3)] public int MaxX { get; set; } = maxX;
    [ProtoMember(4)] public int MaxZ { get; set; } = maxZ;

    // Map coordinates use the outer block edges. Maxima are exclusive.
    internal bool HasArea => MinX < MaxX && MinZ < MaxZ;
    internal long Area => (long)(MaxX - MinX) * (MaxZ - MinZ);
    internal bool Contains(double x, double z) => x >= MinX && x < MaxX && z >= MinZ && z < MaxZ;
    internal TerritoryMapRectangle Clip(TerritoryMapRectangle view) => new(
        Math.Max(MinX, view.MinX), Math.Max(MinZ, view.MinZ), Math.Min(MaxX, view.MaxX), Math.Min(MaxZ, view.MaxZ));
    internal static TerritoryMapRectangle From(TerritoryRectangle bounds) => new(bounds.MinX, bounds.MinZ, bounds.MaxX + 1, bounds.MaxZ + 1);
}

[ProtoContract]
internal struct TerritoryMapEdge(int x1, int z1, int x2, int z2)
{
    [ProtoMember(1)] public int X1 { get; set; } = x1;
    [ProtoMember(2)] public int Z1 { get; set; } = z1;
    [ProtoMember(3)] public int X2 { get; set; } = x2;
    [ProtoMember(4)] public int Z2 { get; set; } = z2;

    internal TerritoryMapEdge? Clip(TerritoryMapRectangle view)
    {
        if (X1 == X2)
        {
            int low = Math.Max(Z1, view.MinZ), high = Math.Min(Z2, view.MaxZ);
            return X1 >= view.MinX && X1 <= view.MaxX && low < high ? new(X1, low, X1, high) : null;
        }
        int left = Math.Max(X1, view.MinX), right = Math.Min(X2, view.MaxX);
        return Z1 >= view.MinZ && Z1 <= view.MaxZ && left < right ? new(left, Z1, right, Z1) : null;
    }
}

[ProtoContract]
internal sealed class TerritoryMapArea
{
    [ProtoMember(1)] public string Id { get; set; } = "";
    [ProtoMember(2)] public string Name { get; set; } = "";
    [ProtoMember(3)] public List<TerritoryMapRectangle> Parts { get; set; } = [];
    [ProtoMember(4)] public List<TerritoryMapEdge> Edges { get; set; } = [];

    internal bool Hits(double x, double z, double fringe) => Parts.Any(part => part.Contains(x, z))
        || Edges.Any(edge => x >= edge.X1 - fringe && x <= edge.X2 + fringe
            && z >= edge.Z1 - fringe && z <= edge.Z2 + fringe);
}

internal static class TerritoryMapGeometry
{
    // The input rectangles have disjoint interiors. An edge shared by two rectangles cancels, including partial edges.
    internal static IEnumerable<TerritoryMapEdge> Outline(IEnumerable<TerritoryMapRectangle> parts)
    {
        var lines = new SortedDictionary<(bool Vertical, int Axis), HashSet<int>>();
        foreach (var part in parts)
        {
            Add(true, part.MinX, part.MinZ, part.MaxZ);
            Add(true, part.MaxX, part.MinZ, part.MaxZ);
            Add(false, part.MinZ, part.MinX, part.MaxX);
            Add(false, part.MaxZ, part.MinX, part.MaxX);
        }
        foreach (var (line, ends) in lines)
        {
            var sorted = ends.Order().ToArray();
            for (int i = 0; i < sorted.Length; i += 2)
                yield return line.Vertical ? new(line.Axis, sorted[i], line.Axis, sorted[i + 1])
                    : new(sorted[i], line.Axis, sorted[i + 1], line.Axis);
        }

        void Add(bool vertical, int axis, int min, int max)
        {
            if (!lines.TryGetValue((vertical, axis), out var ends)) lines.Add((vertical, axis), ends = []);
            if (!ends.Add(min)) ends.Remove(min);
            if (!ends.Add(max)) ends.Remove(max);
        }
    }

    internal static TerritoryMapArea? Clip(string id, string name, TerritoryMapRectangle[] shape, TerritoryMapRectangle view)
    {
        var parts = shape.Select(part => part.Clip(view)).Where(part => part.HasArea).ToList();
        if (parts.Count == 0) return null;
        var edges = new List<TerritoryMapEdge>();
        foreach (var edge in Outline(shape))
            if (edge.Clip(view) is { } visible) edges.Add(visible);
        return new() { Id = id, Name = name, Parts = parts, Edges = edges };
    }
}
