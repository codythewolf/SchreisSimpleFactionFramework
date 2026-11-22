using System;
using System.IO;
using System.Text.Json;

namespace FactionFramework;

internal static class JsonSize
{
    // Use the same serializer/options as publication, without retaining the complete payload.
    internal static long Bytes<T>(T value)
    {
        using var sink = new CountingStream();
        JsonSerializer.Serialize(sink, value);
        return sink.Length;
    }

    private sealed class CountingStream : Stream
    {
        private long count;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => count;
        public override long Position { get => count; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int length) => Write(buffer.AsSpan(offset, length));
        public override void Write(ReadOnlySpan<byte> buffer) => count = checked(count + buffer.Length);
        public override void WriteByte(byte value) => count = checked(count + 1);
        public override int Read(byte[] buffer, int offset, int length) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
