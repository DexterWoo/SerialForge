using System;
using System.Buffers;
using System.Text;
using SerialForge.Core.Checksums;

namespace SerialForge.Core.Buffers
{
    /// <summary>
    /// Stack-only sequential writer over a TX frame or payload <see cref="Span{T}"/>.
    /// </summary>
    public ref struct FrameWriter
    {
        private readonly Span<byte> _span;
        private readonly Endianness _endianness;
        private int _pos;

        /// <summary>Initializes a sequential writer over <paramref name="destination"/> with default byte order <paramref name="endianness"/>.</summary>
        public FrameWriter(Span<byte> destination, Endianness endianness = Endianness.Little)
        {
            _span = destination;
            _endianness = endianness;
            _pos = 0;
        }

        /// <summary>Gets the current write cursor position.</summary>
        public int Position => _pos;

        /// <summary>Gets the total destination capacity in bytes.</summary>
        public int Capacity => _span.Length;

        /// <summary>Gets the remaining writable byte capacity.</summary>
        public int Remaining => _span.Length - _pos;

        /// <summary>Gets the default endianness configured on this writer.</summary>
        public Endianness Endianness => _endianness;

        /// <summary>Gets the underlying full destination span.</summary>
        public Span<byte> Span => _span;

        /// <summary>Gets the slice written so far from offset 0 to <see cref="Position"/>.</summary>
        public Span<byte> WrittenSpan => _span.Slice(0, _pos);

        /// <summary>Moves <see cref="Position"/> to <paramref name="offset"/>.</summary>
        public void Seek(int offset)
        {
            if ((uint)offset > (uint)_span.Length)
                throw new ArgumentOutOfRangeException(nameof(offset));
            _pos = offset;
        }

        /// <summary>Advances <see cref="Position"/> by <paramref name="byteCount"/> bytes without clearing.</summary>
        public void Skip(int byteCount)
        {
            if (byteCount < 0 || byteCount > Remaining)
                throw new ArgumentOutOfRangeException(nameof(byteCount));
            _pos += byteCount;
        }

        /// <summary>Writes <paramref name="count"/> zero bytes and advances <see cref="Position"/>.</summary>
        public void WriteZeroPad(int count)
        {
            if (count < 0 || count > Remaining)
                throw new ArgumentOutOfRangeException(nameof(count));
            _span.Slice(_pos, count).Clear();
            _pos += count;
        }

        /// <summary>Writes an unsigned byte.</summary>
        public void WriteByte(byte value)
        {
            if (Remaining < 1) throw new ArgumentOutOfRangeException(nameof(Position), "Insufficient space for WriteByte.");
            _span[_pos++] = value;
        }

        /// <summary>Writes a signed byte.</summary>
        public void WriteSByte(sbyte value) => WriteByte(unchecked((byte)value));

        /// <summary>Copies <paramref name="source"/> into the destination span and advances <see cref="Position"/>.</summary>
        public void WriteBytes(ReadOnlySpan<byte> source)
        {
            source.CopyTo(_span.Slice(_pos, source.Length));
            _pos += source.Length;
        }

        /// <summary>Writes a 16-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public void WriteUInt16(ushort value) => WriteUInt16(value, _endianness);
        /// <summary>Writes a little-endian 16-bit unsigned integer.</summary>
        public void WriteUInt16LE(ushort value) => WriteUInt16(value, Endianness.Little);
        /// <summary>Writes a big-endian 16-bit unsigned integer.</summary>
        public void WriteUInt16BE(ushort value) => WriteUInt16(value, Endianness.Big);
        /// <summary>Writes a 16-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public void WriteUInt16(ushort value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteUInt16(_span, _pos, value, endianness);
            _pos += 2;
        }

        /// <summary>Writes a 16-bit signed integer using <see cref="Endianness"/>.</summary>
        public void WriteInt16(short value) => WriteInt16(value, _endianness);
        /// <summary>Writes a little-endian 16-bit signed integer.</summary>
        public void WriteInt16LE(short value) => WriteInt16(value, Endianness.Little);
        /// <summary>Writes a big-endian 16-bit signed integer.</summary>
        public void WriteInt16BE(short value) => WriteInt16(value, Endianness.Big);
        /// <summary>Writes a 16-bit signed integer using <paramref name="endianness"/>.</summary>
        public void WriteInt16(short value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteInt16(_span, _pos, value, endianness);
            _pos += 2;
        }

        /// <summary>Writes a 32-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public void WriteUInt32(uint value) => WriteUInt32(value, _endianness);
        /// <summary>Writes a little-endian 32-bit unsigned integer.</summary>
        public void WriteUInt32LE(uint value) => WriteUInt32(value, Endianness.Little);
        /// <summary>Writes a big-endian 32-bit unsigned integer.</summary>
        public void WriteUInt32BE(uint value) => WriteUInt32(value, Endianness.Big);
        /// <summary>Writes a 32-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public void WriteUInt32(uint value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteUInt32(_span, _pos, value, endianness);
            _pos += 4;
        }

        /// <summary>Writes a 32-bit signed integer using <see cref="Endianness"/>.</summary>
        public void WriteInt32(int value) => WriteInt32(value, _endianness);
        /// <summary>Writes a little-endian 32-bit signed integer.</summary>
        public void WriteInt32LE(int value) => WriteInt32(value, Endianness.Little);
        /// <summary>Writes a big-endian 32-bit signed integer.</summary>
        public void WriteInt32BE(int value) => WriteInt32(value, Endianness.Big);
        /// <summary>Writes a 32-bit signed integer using <paramref name="endianness"/>.</summary>
        public void WriteInt32(int value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteInt32(_span, _pos, value, endianness);
            _pos += 4;
        }

        /// <summary>Writes a 64-bit unsigned integer using <see cref="Endianness"/>.</summary>
        public void WriteUInt64(ulong value) => WriteUInt64(value, _endianness);
        /// <summary>Writes a little-endian 64-bit unsigned integer.</summary>
        public void WriteUInt64LE(ulong value) => WriteUInt64(value, Endianness.Little);
        /// <summary>Writes a big-endian 64-bit unsigned integer.</summary>
        public void WriteUInt64BE(ulong value) => WriteUInt64(value, Endianness.Big);
        /// <summary>Writes a 64-bit unsigned integer using <paramref name="endianness"/>.</summary>
        public void WriteUInt64(ulong value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteUInt64(_span, _pos, value, endianness);
            _pos += 8;
        }

        /// <summary>Writes a 64-bit signed integer using <see cref="Endianness"/>.</summary>
        public void WriteInt64(long value) => WriteInt64(value, _endianness);
        /// <summary>Writes a little-endian 64-bit signed integer.</summary>
        public void WriteInt64LE(long value) => WriteInt64(value, Endianness.Little);
        /// <summary>Writes a big-endian 64-bit signed integer.</summary>
        public void WriteInt64BE(long value) => WriteInt64(value, Endianness.Big);
        /// <summary>Writes a 64-bit signed integer using <paramref name="endianness"/>.</summary>
        public void WriteInt64(long value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteInt64(_span, _pos, value, endianness);
            _pos += 8;
        }

        /// <summary>Writes an IEEE-754 32-bit float using <see cref="Endianness"/>.</summary>
        public void WriteSingle(float value) => WriteSingle(value, _endianness);
        /// <summary>Writes a little-endian IEEE-754 32-bit float.</summary>
        public void WriteSingleLE(float value) => WriteSingle(value, Endianness.Little);
        /// <summary>Writes a big-endian IEEE-754 32-bit float.</summary>
        public void WriteSingleBE(float value) => WriteSingle(value, Endianness.Big);
        /// <summary>Writes an IEEE-754 32-bit float using <paramref name="endianness"/>.</summary>
        public void WriteSingle(float value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteSingle(_span, _pos, value, endianness);
            _pos += 4;
        }

        /// <summary>Writes an IEEE-754 64-bit double using <see cref="Endianness"/>.</summary>
        public void WriteDouble(double value) => WriteDouble(value, _endianness);
        /// <summary>Writes a little-endian IEEE-754 64-bit double.</summary>
        public void WriteDoubleLE(double value) => WriteDouble(value, Endianness.Little);
        /// <summary>Writes a big-endian IEEE-754 64-bit double.</summary>
        public void WriteDoubleBE(double value) => WriteDouble(value, Endianness.Big);
        /// <summary>Writes an IEEE-754 64-bit double using <paramref name="endianness"/>.</summary>
        public void WriteDouble(double value, Endianness endianness)
        {
            BinarySpanPrimitives.WriteDouble(_span, _pos, value, endianness);
            _pos += 8;
        }

        /// <summary>Writes <paramref name="value"/> encoded as ASCII and returns the byte count written.</summary>
        public int WriteAscii(string value) => WriteEncodedString(value, Encoding.ASCII);

        /// <summary>Writes <paramref name="value"/> encoded as UTF-8 and returns the byte count written.</summary>
        public int WriteUtf8(string value) => WriteEncodedString(value, Encoding.UTF8);

        /// <summary>Writes an ASCII string into a fixed <paramref name="fieldLength"/> slice padded with <paramref name="padByte"/>.</summary>
        public void WriteAsciiFixed(string value, int fieldLength, byte padByte = 0)
        {
            if (fieldLength < 0 || fieldLength > Remaining)
                throw new ArgumentOutOfRangeException(nameof(fieldLength));
            var slice = _span.Slice(_pos, fieldLength);
            slice.Fill(padByte);
            if (!string.IsNullOrEmpty(value))
            {
                int copyLen = Math.Min(value.Length, fieldLength);
                for (int i = 0; i < copyLen; i++)
                {
                    char c = value[i];
                    slice[i] = c < 0x80 ? (byte)c : (byte)'?';
                }
            }
            _pos += fieldLength;
        }

        /// <summary>Computes and writes a checksum over <c>[startOffset .. startOffset + length)</c> at the current cursor position.</summary>
        public void WriteChecksum(ChecksumAlgorithm algorithm, int startOffset, int length, Endianness? endianness = null)
        {
            int width = ChecksumAlgorithms.GetByteWidth(algorithm);
            if (width == 0) return;
            var region = _span.Slice(startOffset, length);
            var target = _span.Slice(_pos, width);
            ChecksumAlgorithms.Write(algorithm, region, target, endianness ?? _endianness);
            _pos += width;
        }

        private int WriteEncodedString(string value, Encoding encoding)
        {
            if (string.IsNullOrEmpty(value)) return 0;
#if NET8_0_OR_GREATER
            int written = encoding.GetBytes(value.AsSpan(), _span.Slice(_pos));
            _pos += written;
            return written;
#else
            int byteCount = encoding.GetByteCount(value);
            if (byteCount > Remaining)
                throw new ArgumentOutOfRangeException(nameof(value), "Destination span too small for encoded string.");
            byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
            try
            {
                int actual = encoding.GetBytes(value, 0, value.Length, rented, 0);
                rented.AsSpan(0, actual).CopyTo(_span.Slice(_pos, actual));
                _pos += actual;
                return actual;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
#endif
        }
    }
}
