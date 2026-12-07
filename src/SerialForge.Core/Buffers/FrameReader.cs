using System;
using System.Text;

namespace SerialForge.Core.Buffers
{
    /// <summary>Delegate that decodes a typed response from a sequential <see cref="FrameReader"/>.</summary>
    public delegate TResponse FrameReaderDecoder<out TResponse>(ref FrameReader reader);

    /// <summary>
    /// Sequential cursor over a byte span frame or payload.
    /// Eliminates manual byte-offset arithmetic with zero heap allocation.
    /// </summary>
#if NET40
    public struct FrameReader
#else
    public ref struct FrameReader
#endif
    {
        private readonly ReadOnlyByteSpan _span;
        private readonly Endianness _endianness;
        private int _pos;

        /// <summary>Initializes a sequential reader over <paramref name="span"/> with default byte order <paramref name="endianness"/>.</summary>
        public FrameReader(ReadOnlyByteSpan span, Endianness endianness = Endianness.Little)
        {
            _span = span;
            _endianness = endianness;
            _pos = 0;
        }

        /// <summary>Gets the current byte cursor position.</summary>
        public int Position => _pos;

        /// <summary>Gets the total span length in bytes.</summary>
        public int Length => _span.Length;

        /// <summary>Gets the remaining unread byte count.</summary>
        public int Remaining => _span.Length - _pos;

        /// <summary>Gets the default endianness configured on this reader.</summary>
        public Endianness Endianness => _endianness;

        /// <summary>Gets the underlying full span.</summary>
        public ReadOnlyByteSpan Span => _span;

        /// <summary>Gets the unread slice starting at <see cref="Position"/>.</summary>
        public ReadOnlyByteSpan RemainingSpan => _span.Slice(_pos);

        /// <summary>Moves <see cref="Position"/> to <paramref name="offset"/>.</summary>
        public void Seek(int offset)
        {
            if ((uint)offset > (uint)_span.Length)
                throw new ArgumentOutOfRangeException(nameof(offset), $"Offset {offset} is out of bounds [0..{_span.Length}].");
            _pos = offset;
        }

        /// <summary>Advances <see cref="Position"/> by <paramref name="byteCount"/> bytes.</summary>
        public void Skip(int byteCount)
        {
            if (byteCount < 0 || byteCount > Remaining)
                throw new ArgumentOutOfRangeException(nameof(byteCount), $"Cannot skip {byteCount}B at offset {_pos} (remaining {Remaining}B).");
            _pos += byteCount;
        }

        /// <summary>Reads a byte at <see cref="Position"/> + <paramref name="lookahead"/> without advancing.</summary>
        public byte PeekByte(int lookahead = 0)
        {
            if (lookahead < 0 || lookahead >= Remaining)
                throw new ArgumentOutOfRangeException(nameof(lookahead));
            return _span[_pos + lookahead];
        }

        /// <summary>Attempts to peek a byte at <see cref="Position"/> + <paramref name="lookahead"/> without advancing.</summary>
        public bool TryPeekByte(out byte value, int lookahead = 0)
        {
            if (lookahead >= 0 && lookahead < Remaining)
            {
                value = _span[_pos + lookahead];
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads an unsigned byte and advances by 1 byte.</summary>
        public byte ReadByte()
        {
            if (Remaining < 1) throw new ArgumentOutOfRangeException(nameof(Position), "Insufficient bytes for ReadByte.");
            return _span[_pos++];
        }

        /// <summary>Reads a signed byte and advances by 1 byte.</summary>
        public sbyte ReadSByte() => unchecked((sbyte)ReadByte());

        /// <summary>Attempts to read an unsigned byte.</summary>
        public bool TryReadByte(out byte value)
        {
            if (Remaining >= 1)
            {
                value = _span[_pos++];
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Attempts to read a signed byte.</summary>
        public bool TryReadSByte(out sbyte value)
        {
            if (TryReadByte(out byte b))
            {
                value = unchecked((sbyte)b);
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads a 16-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public ushort ReadUInt16() => ReadUInt16(_endianness);
        /// <summary>Reads a little-endian 16-bit unsigned integer.</summary>
        public ushort ReadUInt16LE() => ReadUInt16(Endianness.Little);
        /// <summary>Reads a big-endian 16-bit unsigned integer.</summary>
        public ushort ReadUInt16BE() => ReadUInt16(Endianness.Big);
        /// <summary>Reads a 16-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public ushort ReadUInt16(Endianness endianness)
        {
            ushort v = BinarySpanPrimitives.ReadUInt16(_span, _pos, endianness);
            _pos += 2;
            return v;
        }

        /// <summary>Attempts to read a 16-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public bool TryReadUInt16(out ushort value) => TryReadUInt16(out value, _endianness);
        /// <summary>Attempts to read a 16-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public bool TryReadUInt16(out ushort value, Endianness endianness)
        {
            if (Remaining >= 2)
            {
                value = BinarySpanPrimitives.ReadUInt16(_span, _pos, endianness);
                _pos += 2;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads a 16-bit signed integer using <see cref="Endianness"/>.</summary>
        public short ReadInt16() => ReadInt16(_endianness);
        /// <summary>Reads a little-endian 16-bit signed integer.</summary>
        public short ReadInt16LE() => ReadInt16(Endianness.Little);
        /// <summary>Reads a big-endian 16-bit signed integer.</summary>
        public short ReadInt16BE() => ReadInt16(Endianness.Big);
        /// <summary>Reads a 16-bit signed integer using <paramref name="endianness"/>.</summary>
        public short ReadInt16(Endianness endianness)
        {
            short v = BinarySpanPrimitives.ReadInt16(_span, _pos, endianness);
            _pos += 2;
            return v;
        }

        /// <summary>Attempts to read a 16-bit signed integer using <see cref="Endianness"/>.</summary>
        public bool TryReadInt16(out short value) => TryReadInt16(out value, _endianness);
        /// <summary>Attempts to read a 16-bit signed integer using <paramref name="endianness"/>.</summary>
        public bool TryReadInt16(out short value, Endianness endianness)
        {
            if (Remaining >= 2)
            {
                value = BinarySpanPrimitives.ReadInt16(_span, _pos, endianness);
                _pos += 2;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads a 32-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public uint ReadUInt32() => ReadUInt32(_endianness);
        /// <summary>Reads a little-endian 32-bit unsigned integer.</summary>
        public uint ReadUInt32LE() => ReadUInt32(Endianness.Little);
        /// <summary>Reads a big-endian 32-bit unsigned integer.</summary>
        public uint ReadUInt32BE() => ReadUInt32(Endianness.Big);
        /// <summary>Reads a 32-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public uint ReadUInt32(Endianness endianness)
        {
            uint v = BinarySpanPrimitives.ReadUInt32(_span, _pos, endianness);
            _pos += 4;
            return v;
        }

        /// <summary>Attempts to read a 32-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public bool TryReadUInt32(out uint value) => TryReadUInt32(out value, _endianness);
        /// <summary>Attempts to read a 32-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public bool TryReadUInt32(out uint value, Endianness endianness)
        {
            if (Remaining >= 4)
            {
                value = BinarySpanPrimitives.ReadUInt32(_span, _pos, endianness);
                _pos += 4;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads a 32-bit signed integer using <see cref="Endianness"/>.</summary>
        public int ReadInt32() => ReadInt32(_endianness);
        /// <summary>Reads a little-endian 32-bit signed integer.</summary>
        public int ReadInt32LE() => ReadInt32(Endianness.Little);
        /// <summary>Reads a big-endian 32-bit signed integer.</summary>
        public int ReadInt32BE() => ReadInt32(Endianness.Big);
        /// <summary>Reads a 32-bit signed integer using <paramref name="endianness"/>.</summary>
        public int ReadInt32(Endianness endianness)
        {
            int v = BinarySpanPrimitives.ReadInt32(_span, _pos, endianness);
            _pos += 4;
            return v;
        }

        /// <summary>Attempts to read a 32-bit signed integer using <see cref="Endianness"/>.</summary>
        public bool TryReadInt32(out int value) => TryReadInt32(out value, _endianness);
        /// <summary>Attempts to read a 32-bit signed integer using <paramref name="endianness"/>.</summary>
        public bool TryReadInt32(out int value, Endianness endianness)
        {
            if (Remaining >= 4)
            {
                value = BinarySpanPrimitives.ReadInt32(_span, _pos, endianness);
                _pos += 4;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads a 64-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public ulong ReadUInt64() => ReadUInt64(_endianness);
        /// <summary>Reads a little-endian 64-bit unsigned integer.</summary>
        public ulong ReadUInt64LE() => ReadUInt64(Endianness.Little);
        /// <summary>Reads a big-endian 64-bit unsigned integer.</summary>
        public ulong ReadUInt64BE() => ReadUInt64(Endianness.Big);
        /// <summary>Reads a 64-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public ulong ReadUInt64(Endianness endianness)
        {
            ulong v = BinarySpanPrimitives.ReadUInt64(_span, _pos, endianness);
            _pos += 8;
            return v;
        }

        /// <summary>Attempts to read a 64-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public bool TryReadUInt64(out ulong value) => TryReadUInt64(out value, _endianness);
        /// <summary>Attempts to read a 64-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public bool TryReadUInt64(out ulong value, Endianness endianness)
        {
            if (Remaining >= 8)
            {
                value = BinarySpanPrimitives.ReadUInt64(_span, _pos, endianness);
                _pos += 8;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads a 64-bit signed integer using <see cref="Endianness"/>.</summary>
        public long ReadInt64() => ReadInt64(_endianness);
        /// <summary>Reads a little-endian 64-bit signed integer.</summary>
        public long ReadInt64LE() => ReadInt64(Endianness.Little);
        /// <summary>Reads a big-endian 64-bit signed integer.</summary>
        public long ReadInt64BE() => ReadInt64(Endianness.Big);
        /// <summary>Reads a 64-bit signed integer using <paramref name="endianness"/>.</summary>
        public long ReadInt64(Endianness endianness)
        {
            long v = BinarySpanPrimitives.ReadInt64(_span, _pos, endianness);
            _pos += 8;
            return v;
        }

        /// <summary>Attempts to read a 64-bit signed integer using <see cref="Endianness"/>.</summary>
        public bool TryReadInt64(out long value) => TryReadInt64(out value, _endianness);
        /// <summary>Attempts to read a 64-bit signed integer using <paramref name="endianness"/>.</summary>
        public bool TryReadInt64(out long value, Endianness endianness)
        {
            if (Remaining >= 8)
            {
                value = BinarySpanPrimitives.ReadInt64(_span, _pos, endianness);
                _pos += 8;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads an IEEE-754 32-bit float using <see cref="Endianness"/>.</summary>
        public float ReadSingle() => ReadSingle(_endianness);
        /// <summary>Reads a little-endian IEEE-754 32-bit float.</summary>
        public float ReadSingleLE() => ReadSingle(Endianness.Little);
        /// <summary>Reads a big-endian IEEE-754 32-bit float.</summary>
        public float ReadSingleBE() => ReadSingle(Endianness.Big);
        /// <summary>Reads an IEEE-754 32-bit float using <paramref name="endianness"/>.</summary>
        public float ReadSingle(Endianness endianness)
        {
            float v = BinarySpanPrimitives.ReadSingle(_span, _pos, endianness);
            _pos += 4;
            return v;
        }

        /// <summary>Attempts to read an IEEE-754 32-bit float using <see cref="Endianness"/>.</summary>
        public bool TryReadSingle(out float value) => TryReadSingle(out value, _endianness);
        /// <summary>Attempts to read an IEEE-754 32-bit float using <paramref name="endianness"/>.</summary>
        public bool TryReadSingle(out float value, Endianness endianness)
        {
            if (Remaining >= 4)
            {
                value = BinarySpanPrimitives.ReadSingle(_span, _pos, endianness);
                _pos += 4;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Reads an IEEE-754 64-bit double using <see cref="Endianness"/>.</summary>
        public double ReadDouble() => ReadDouble(_endianness);
        /// <summary>Reads a little-endian IEEE-754 64-bit double.</summary>
        public double ReadDoubleLE() => ReadDouble(Endianness.Little);
        /// <summary>Reads a big-endian IEEE-754 64-bit double.</summary>
        public double ReadDoubleBE() => ReadDouble(Endianness.Big);
        /// <summary>Reads an IEEE-754 64-bit double using <paramref name="endianness"/>.</summary>
        public double ReadDouble(Endianness endianness)
        {
            double v = BinarySpanPrimitives.ReadDouble(_span, _pos, endianness);
            _pos += 8;
            return v;
        }

        /// <summary>Attempts to read an IEEE-754 64-bit double using <see cref="Endianness"/>.</summary>
        public bool TryReadDouble(out double value) => TryReadDouble(out value, _endianness);
        /// <summary>Attempts to read an IEEE-754 64-bit double using <paramref name="endianness"/>.</summary>
        public bool TryReadDouble(out double value, Endianness endianness)
        {
            if (Remaining >= 8)
            {
                value = BinarySpanPrimitives.ReadDouble(_span, _pos, endianness);
                _pos += 8;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>Slices and consumes <paramref name="length"/> bytes from the current position.</summary>
        public ReadOnlyByteSpan ReadBytes(int length)
        {
            if (length < 0 || length > Remaining)
                throw new ArgumentOutOfRangeException(nameof(length), $"Cannot read {length}B at offset {_pos} (remaining {Remaining}B).");
            var slice = _span.Slice(_pos, length);
            _pos += length;
            return slice;
        }

        /// <summary>Attempts to slice and consume <paramref name="length"/> bytes.</summary>
        public bool TryReadBytes(int length, out ReadOnlyByteSpan bytes)
        {
            if (length >= 0 && length <= Remaining)
            {
                bytes = _span.Slice(_pos, length);
                _pos += length;
                return true;
            }
            bytes = ReadOnlyByteSpan.Empty;
            return false;
        }

        /// <summary>Reads a fixed-length ASCII string.</summary>
        public string ReadAscii(int length) => BinarySpanPrimitives.ReadString(ReadBytes(length), Encoding.ASCII, trimNullTerminator: false);
        /// <summary>Reads a NUL-terminated fixed-field ASCII string.</summary>
        public string ReadAsciiZ(int fieldLength) => BinarySpanPrimitives.ReadString(ReadBytes(fieldLength), Encoding.ASCII, trimNullTerminator: true);
        /// <summary>Reads a fixed-length UTF-8 string.</summary>
        public string ReadUtf8(int length) => BinarySpanPrimitives.ReadString(ReadBytes(length), Encoding.UTF8, trimNullTerminator: false);
        /// <summary>Reads a NUL-terminated fixed-field UTF-8 string.</summary>
        public string ReadUtf8Z(int fieldLength) => BinarySpanPrimitives.ReadString(ReadBytes(fieldLength), Encoding.UTF8, trimNullTerminator: true);
    }
}
