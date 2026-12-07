using System;
using System.Collections.Concurrent;
using SerialForge.Core.Buffers;

namespace SerialForge.Core.Compat.Net40
{
    /// <summary>
    /// Lightweight power-of-2 bucketed array pool for <c>net40</c> where <c>System.Buffers.ArrayPool&lt;T&gt;</c> is unavailable.
    /// </summary>
    internal sealed class ArrayPool<T>
    {
        private const int MinBucketShift = 4; // 16 elements
        private const int BucketCount = 17;   // up to 1,048,576 elements
        private const int MaxPerBucket = 16;

        public static ArrayPool<T> Shared { get; } = new ArrayPool<T>();

        private readonly ConcurrentStack<T[]>[] _buckets;

        private ArrayPool()
        {
            _buckets = new ConcurrentStack<T[]>[BucketCount];
            for (int i = 0; i < BucketCount; i++)
            {
                _buckets[i] = new ConcurrentStack<T[]>();
            }
        }

        public T[] Rent(int minimumLength)
        {
            if (minimumLength < 0) throw new ArgumentOutOfRangeException(nameof(minimumLength));
            if (minimumLength == 0) return new T[0];

            int bucketIdx = SelectBucketIndex(minimumLength);
            if (bucketIdx < BucketCount)
            {
                if (_buckets[bucketIdx].TryPop(out T[]? pooled) && pooled != null)
                {
                    return pooled;
                }
                return new T[1 << (bucketIdx + MinBucketShift)];
            }

            return new T[minimumLength];
        }

        public void Return(T[] array, bool clearArray = false)
        {
            if (array == null || array.Length == 0) return;

            int bucketIdx = SelectExactBucketIndex(array.Length);
            if (bucketIdx < 0 || bucketIdx >= BucketCount) return;

            if (clearArray)
            {
                Array.Clear(array, 0, array.Length);
            }

            ConcurrentStack<T[]> bucket = _buckets[bucketIdx];
            if (bucket.Count < MaxPerBucket)
            {
                bucket.Push(array);
            }
        }

        private static int SelectBucketIndex(int length)
        {
            int size = 1 << MinBucketShift;
            int idx = 0;
            while (size < length && idx < BucketCount)
            {
                size <<= 1;
                idx++;
            }
            return idx;
        }

        private static int SelectExactBucketIndex(int length)
        {
            if ((length & (length - 1)) != 0 || length < (1 << MinBucketShift))
                return -1;

            int idx = 0;
            int size = 1 << MinBucketShift;
            while (size < length)
            {
                size <<= 1;
                idx++;
            }
            return idx < BucketCount ? idx : -1;
        }
    }

    /// <summary>
    /// Endian-explicit binary primitive helpers for <c>net40</c> mirroring <c>System.Buffers.Binary.BinaryPrimitives</c>.
    /// </summary>
    internal static class BinaryPrimitives
    {
        public static ushort ReadUInt16LittleEndian(ReadOnlyByteSlice s) =>
            (ushort)(s[0] | (s[1] << 8));

        public static ushort ReadUInt16BigEndian(ReadOnlyByteSlice s) =>
            (ushort)((s[0] << 8) | s[1]);

        public static short ReadInt16LittleEndian(ReadOnlyByteSlice s) =>
            unchecked((short)ReadUInt16LittleEndian(s));

        public static short ReadInt16BigEndian(ReadOnlyByteSlice s) =>
            unchecked((short)ReadUInt16BigEndian(s));

        public static uint ReadUInt32LittleEndian(ReadOnlyByteSlice s) =>
            (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24));

        public static uint ReadUInt32BigEndian(ReadOnlyByteSlice s) =>
            (uint)((s[0] << 24) | (s[1] << 16) | (s[2] << 8) | s[3]);

        public static int ReadInt32LittleEndian(ReadOnlyByteSlice s) =>
            unchecked((int)ReadUInt32LittleEndian(s));

        public static int ReadInt32BigEndian(ReadOnlyByteSlice s) =>
            unchecked((int)ReadUInt32BigEndian(s));

        public static ulong ReadUInt64LittleEndian(ReadOnlyByteSlice s) =>
            ReadUInt32LittleEndian(s) | ((ulong)ReadUInt32LittleEndian(s.Slice(4, 4)) << 32);

        public static ulong ReadUInt64BigEndian(ReadOnlyByteSlice s) =>
            ((ulong)ReadUInt32BigEndian(s) << 32) | ReadUInt32BigEndian(s.Slice(4, 4));

        public static long ReadInt64LittleEndian(ReadOnlyByteSlice s) =>
            unchecked((long)ReadUInt64LittleEndian(s));

        public static long ReadInt64BigEndian(ReadOnlyByteSlice s) =>
            unchecked((long)ReadUInt64BigEndian(s));

        public static void WriteUInt16LittleEndian(ByteSlice d, ushort v)
        {
            d[0] = (byte)v;
            d[1] = (byte)(v >> 8);
        }

        public static void WriteUInt16BigEndian(ByteSlice d, ushort v)
        {
            d[0] = (byte)(v >> 8);
            d[1] = (byte)v;
        }

        public static void WriteInt16LittleEndian(ByteSlice d, short v) =>
            WriteUInt16LittleEndian(d, unchecked((ushort)v));

        public static void WriteInt16BigEndian(ByteSlice d, short v) =>
            WriteUInt16BigEndian(d, unchecked((ushort)v));

        public static void WriteUInt32LittleEndian(ByteSlice d, uint v)
        {
            d[0] = (byte)v;
            d[1] = (byte)(v >> 8);
            d[2] = (byte)(v >> 16);
            d[3] = (byte)(v >> 24);
        }

        public static void WriteUInt32BigEndian(ByteSlice d, uint v)
        {
            d[0] = (byte)(v >> 24);
            d[1] = (byte)(v >> 16);
            d[2] = (byte)(v >> 8);
            d[3] = (byte)v;
        }

        public static void WriteInt32LittleEndian(ByteSlice d, int v) =>
            WriteUInt32LittleEndian(d, unchecked((uint)v));

        public static void WriteInt32BigEndian(ByteSlice d, int v) =>
            WriteUInt32BigEndian(d, unchecked((uint)v));

        public static void WriteUInt64LittleEndian(ByteSlice d, ulong v)
        {
            WriteUInt32LittleEndian(d, (uint)v);
            WriteUInt32LittleEndian(d.Slice(4, 4), (uint)(v >> 32));
        }

        public static void WriteUInt64BigEndian(ByteSlice d, ulong v)
        {
            WriteUInt32BigEndian(d, (uint)(v >> 32));
            WriteUInt32BigEndian(d.Slice(4, 4), (uint)v);
        }

        public static void WriteInt64LittleEndian(ByteSlice d, long v) =>
            WriteUInt64LittleEndian(d, unchecked((ulong)v));

        public static void WriteInt64BigEndian(ByteSlice d, long v) =>
            WriteUInt64BigEndian(d, unchecked((ulong)v));
    }
}
