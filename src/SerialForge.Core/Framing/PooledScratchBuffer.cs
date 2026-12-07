using System;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>
    /// Internal pooled growable byte buffer owned by a single decoder instance.
    /// Keeps steady-state heap allocation at zero while enforcing a strict maximum frame capacity.
    /// </summary>
    internal struct PooledScratchBuffer : IDisposable
    {
        private byte[] _buffer;
        private int _length;
        private readonly int _maxCapacity;

        public PooledScratchBuffer(int initialCapacity, int maxCapacity)
        {
            _maxCapacity = maxCapacity;
            int cap = Math.Min(Math.Max(initialCapacity, 8), maxCapacity);
            _buffer = ArrayPool<byte>.Shared.Rent(cap);
            _length = 0;
        }

        public int Length => _length;
        public int MaxCapacity => _maxCapacity;
        public int RemainingCapacity => _maxCapacity - _length;

        public ByteSpan AsSpan() => _buffer.AsSpan(0, _length);
        public ByteSpan Slice(int start, int length) => _buffer.AsSpan(start, length);

        public void Clear() => _length = 0;

        public bool TryAppend(byte b)
        {
            if (_length >= _maxCapacity) return false;
            EnsureCapacity(_length + 1);
            _buffer[_length++] = b;
            return true;
        }

        public bool TryAppendRange(ReadOnlyByteSpan data)
        {
            if (data.Length > _maxCapacity - _length) return false;
            if (data.IsEmpty) return true;
            EnsureCapacity(_length + data.Length);
            data.CopyTo(_buffer.AsSpan(_length, data.Length));
            _length += data.Length;
            return true;
        }

        public void AppendUnchecked(ReadOnlyByteSpan data)
        {
            if (data.IsEmpty) return;
            EnsureCapacity(_length + data.Length);
            data.CopyTo(_buffer.AsSpan(_length, data.Length));
            _length += data.Length;
        }

        public void RemovePrefix(int count)
        {
            if (count <= 0) return;
            if (count >= _length)
            {
                _length = 0;
                return;
            }
            int remaining = _length - count;
            Buffer.BlockCopy(_buffer, count, _buffer, 0, remaining);
            _length = remaining;
        }

        private void EnsureCapacity(int needed)
        {
            if (needed <= _buffer.Length) return;
            int nextCap = Math.Min(_maxCapacity, Math.Max(_buffer.Length * 2, needed));
            byte[] grown = ArrayPool<byte>.Shared.Rent(nextCap);
            if (_length > 0)
            {
                Buffer.BlockCopy(_buffer, 0, grown, 0, _length);
            }
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = grown;
        }

        public void Dispose()
        {
            byte[] buf = _buffer;
            _buffer = ArrayCompat.EmptyBytes;
            _length = 0;
            if (buf.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }
    }
}
