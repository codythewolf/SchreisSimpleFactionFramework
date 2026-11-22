using System;

namespace FactionFramework;

// A single private restoration payload, replaced only after a successful native publication.
// Neither the native save nor callers receive an alias to this byte array.
internal sealed class WorldRegisterSnapshot
{
    private readonly byte[] bytes;
    internal WorldRegisterSnapshot(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        this.bytes = (byte[])bytes.Clone();
    }
    internal byte[] CopyBytes() => (byte[])bytes.Clone();
}
