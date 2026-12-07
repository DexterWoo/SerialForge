using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace SerialForge.Core.Buffers
{
    /// <summary>
    /// Endian-explicit, zero-boxing primitive readers and writers over spans,
    /// compatible with both <c>net8.0</c> and <c>netstandard2.0</c>.
    /// </summary>
    public static class BinarySpanPrimitives
    {
#if !NET8_0_OR_GREATER
        [StructLayout(LayoutKind.Explicit)]
        private struct Int32SingleUnion
        {
            [FieldOffset(0)] public int IntBits;
            [FieldOffset(0)] public float FloatValue;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct Int64DoubleUnion
        {
            [FieldOffset(0)] public long LongBits;
            [FieldOffset(0)] public double DoubleValue;
        }
#endif

        /// <summary>Reads an unsigned 8-bit integer at <paramref name="offset"/>.</summary>
        public static byte ReadUInt8(ReadOnlySpan<byte> source, int offset) => source[offset];

        /// <summary>Reads a signed 8-bit integer at <paramref name="offset"/>.</summary>
        public static sbyte ReadInt8(ReadOnlySpan<byte> source, int offset) => unchecked((sbyte)source[offset]);

        /// <summary>Reads an unsigned 16-bit integer at <paramref name="offset"/>.</summary>
        public static ushort ReadUInt16(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little) =>
            endianness == Endianness.Little
                ? BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(offset, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(source.Slice(offset, 2));

        /// <summary>Reads a signed 16-bit integer at <paramref name="offset"/>.</summary>
        public static short ReadInt16(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little) =>
            endianness == Endianness.Little
                ? BinaryPrimitives.ReadInt16LittleEndian(source.Slice(offset, 2))
                : BinaryPrimitives.ReadInt16BigEndian(source.Slice(offset, 2));

        /// <summary>Reads an unsigned 32-bit integer at <paramref name="offset"/>.</summary>
        public static uint ReadUInt32(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little) =>
            endianness == Endianness.Little
                ? BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(offset, 4))
                : BinaryPrimitives.ReadUInt32BigEndian(source.Slice(offset, 4));

        /// <summary>Reads a signed 32-bit integer at <paramref name="offset"/>.</summary>
        public static int ReadInt32(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little) =>
            endianness == Endianness.Little
                ? BinaryPrimitives.ReadInt32LittleEndian(source.Slice(offset, 4))
                : BinaryPrimitives.ReadInt32BigEndian(source.Slice(offset, 4));

        /// <summary>Reads an unsigned 64-bit integer at <paramref name="offset"/>.</summary>
        public static ulong ReadUInt64(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little) =>
            endianness == Endianness.Little
                ? BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(offset, 8))
                : BinaryPrimitives.ReadUInt64BigEndian(source.Slice(offset, 8));

        /// <summary>Reads a signed 64-bit integer at <paramref name="offset"/>.</summary>
        public static long ReadInt64(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little) =>
            endianness == Endianness.Little
                ? BinaryPrimitives.ReadInt64LittleEndian(source.Slice(offset, 8))
                : BinaryPrimitives.ReadInt64BigEndian(source.Slice(offset, 8));

        /// <summary>Reads an IEEE-754 32-bit float at <paramref name="offset"/>.</summary>
        public static float ReadSingle(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little)
        {
#if NET8_0_OR_GREATER
            return endianness == Endianness.Little
                ? BinaryPrimitives.ReadSingleLittleEndian(source.Slice(offset, 4))
                : BinaryPrimitives.ReadSingleBigEndian(source.Slice(offset, 4));
#else
            int bits = ReadInt32(source, offset, endianness);
            return new Int32SingleUnion { IntBits = bits }.FloatValue;
#endif
        }

        /// <summary>Reads an IEEE-754 64-bit double at <paramref name="offset"/>.</summary>
        public static double ReadDouble(ReadOnlySpan<byte> source, int offset, Endianness endianness = Endianness.Little)
        {
#if NET8_0_OR_GREATER
            return endianness == Endianness.Little
                ? BinaryPrimitives.ReadDoubleLittleEndian(source.Slice(offset, 8))
                : BinaryPrimitives.ReadDoubleBigEndian(source.Slice(offset, 8));
#else
            long bits = ReadInt64(source, offset, endianness);
            return new Int64DoubleUnion { LongBits = bits }.DoubleValue;
#endif
        }

        /// <summary>Writes an unsigned 16-bit integer at <paramref name="offset"/>.</summary>
        public static void WriteUInt16(Span<byte> destination, int offset, ushort value, Endianness endianness = Endianness.Little)
        {
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), value);
            else
                BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(offset, 2), value);
        }

        /// <summary>Writes a signed 16-bit integer at <paramref name="offset"/>.</summary>
        public static void WriteInt16(Span<byte> destination, int offset, short value, Endianness endianness = Endianness.Little)
        {
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(offset, 2), value);
            else
                BinaryPrimitives.WriteInt16BigEndian(destination.Slice(offset, 2), value);
        }

        /// <summary>Writes an unsigned 32-bit integer at <paramref name="offset"/>.</summary>
        public static void WriteUInt32(Span<byte> destination, int offset, uint value, Endianness endianness = Endianness.Little)
        {
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(offset, 4), value);
            else
                BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(offset, 4), value);
        }

        /// <summary>Writes a signed 32-bit integer at <paramref name="offset"/>.</summary>
        public static void WriteInt32(Span<byte> destination, int offset, int value, Endianness endianness = Endianness.Little)
        {
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(offset, 4), value);
            else
                BinaryPrimitives.WriteInt32BigEndian(destination.Slice(offset, 4), value);
        }

        /// <summary>Writes an unsigned 64-bit integer at <paramref name="offset"/>.</summary>
        public static void WriteUInt64(Span<byte> destination, int offset, ulong value, Endianness endianness = Endianness.Little)
        {
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(offset, 8), value);
            else
                BinaryPrimitives.WriteUInt64BigEndian(destination.Slice(offset, 8), value);
        }

        /// <summary>Writes a signed 64-bit integer at <paramref name="offset"/>.</summary>
        public static void WriteInt64(Span<byte> destination, int offset, long value, Endianness endianness = Endianness.Little)
        {
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(offset, 8), value);
            else
                BinaryPrimitives.WriteInt64BigEndian(destination.Slice(offset, 8), value);
        }

        /// <summary>Writes an IEEE-754 32-bit float at <paramref name="offset"/>.</summary>
        public static void WriteSingle(Span<byte> destination, int offset, float value, Endianness endianness = Endianness.Little)
        {
#if NET8_0_OR_GREATER
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(offset, 4), value);
            else
                BinaryPrimitives.WriteSingleBigEndian(destination.Slice(offset, 4), value);
#else
            int bits = new Int32SingleUnion { FloatValue = value }.IntBits;
            WriteInt32(destination, offset, bits, endianness);
#endif
        }

        /// <summary>Writes an IEEE-754 64-bit double at <paramref name="offset"/>.</summary>
        public static void WriteDouble(Span<byte> destination, int offset, double value, Endianness endianness = Endianness.Little)
        {
#if NET8_0_OR_GREATER
            if (endianness == Endianness.Little)
                BinaryPrimitives.WriteDoubleLittleEndian(destination.Slice(offset, 8), value);
            else
                BinaryPrimitives.WriteDoubleBigEndian(destination.Slice(offset, 8), value);
#else
            long bits = new Int64DoubleUnion { DoubleValue = value }.LongBits;
            WriteInt64(destination, offset, bits, endianness);
#endif
        }

        /// <summary>Decodes <paramref name="source"/> using <paramref name="encoding"/>, optionally stopping at the first NUL terminator.</summary>
        public static string ReadString(ReadOnlySpan<byte> source, Encoding encoding, bool trimNullTerminator = false)
        {
            if (source.IsEmpty) return string.Empty;
            if (trimNullTerminator)
            {
                int nul = source.IndexOf((byte)0);
                if (nul >= 0) source = source.Slice(0, nul);
                if (source.IsEmpty) return string.Empty;
            }

#if NET8_0_OR_GREATER
            return encoding.GetString(source);
#else
            byte[] rented = ArrayPool<byte>.Shared.Rent(source.Length);
            try
            {
                source.CopyTo(rented);
                return encoding.GetString(rented, 0, source.Length);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
#endif
        }

        /// <summary>Decodes the entire span as ASCII text.</summary>
        public static string ReadAscii(ReadOnlySpan<byte> source) =>
            ReadString(source, Encoding.ASCII, trimNullTerminator: false);

        /// <summary>Decodes NUL-terminated ASCII text from <paramref name="source"/>.</summary>
        public static string ReadAsciiZ(ReadOnlySpan<byte> source) =>
            ReadString(source, Encoding.ASCII, trimNullTerminator: true);

        /// <summary>Decodes the entire span as UTF-8 text.</summary>
        public static string ReadUtf8(ReadOnlySpan<byte> source) =>
            ReadString(source, Encoding.UTF8, trimNullTerminator: false);

        /// <summary>Decodes NUL-terminated UTF-8 text from <paramref name="source"/>.</summary>
        public static string ReadUtf8Z(ReadOnlySpan<byte> source) =>
            ReadString(source, Encoding.UTF8, trimNullTerminator: true);
    }
}
