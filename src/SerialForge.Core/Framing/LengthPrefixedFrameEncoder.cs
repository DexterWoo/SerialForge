using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>Encoder paired with <see cref="LengthPrefixedFrameDecoder"/>.</summary>
    public sealed class LengthPrefixedFrameEncoder : IFrameEncoder
    {
        private readonly byte[] _syncHeader;
        private readonly byte[] _trailer;
        private readonly int _lengthFieldOffset;
        private readonly int _lengthFieldSize;
        private readonly Endianness _lengthEndianness;
        private readonly int _lengthAdjustment;
        private readonly int _prefixSize;
        private readonly int _maxFrameLength;
        private readonly byte _padByte;
        private readonly ChecksumSpec? _checksum;
        private readonly int _trailingChecksumWidth;

        /// <summary>Initializes a new length-prefixed frame encoder.</summary>
        public LengthPrefixedFrameEncoder(LengthPrefixedOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.LengthFieldSize != 1 && options.LengthFieldSize != 2 && options.LengthFieldSize != 4)
                throw new ArgumentOutOfRangeException(nameof(options), "LengthFieldSize must be 1, 2, or 4.");
            if (options.LengthFieldOffset < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "LengthFieldOffset cannot be negative.");

            _syncHeader = options.SyncHeader != null && options.SyncHeader.Length > 0
                ? (byte[])options.SyncHeader.Clone()
                : ArrayCompat.EmptyBytes;
            _trailer = options.Trailer != null && options.Trailer.Length > 0
                ? (byte[])options.Trailer.Clone()
                : ArrayCompat.EmptyBytes;
            _lengthFieldOffset = options.LengthFieldOffset;
            if (_syncHeader.Length > 0 && _lengthFieldOffset < _syncHeader.Length)
                throw new ArgumentOutOfRangeException(nameof(options), "LengthFieldOffset cannot overlap SyncHeader.");

            _lengthFieldSize = options.LengthFieldSize;
            _lengthEndianness = options.LengthEndianness;
            _lengthAdjustment = options.LengthAdjustment;
            _prefixSize = _lengthFieldOffset + _lengthFieldSize;
            _maxFrameLength = options.MaxFrameLength;
            _padByte = options.PadByte;
            _checksum = options.Checksum;
            _trailingChecksumWidth = (_checksum.HasValue && _checksum.Value.TargetOffset < 0)
                ? _checksum.Value.ByteWidth
                : 0;
        }

        /// <inheritdoc />
        public int GetMaxEncodedLength(int payloadLength) => _prefixSize + payloadLength + _trailingChecksumWidth + _trailer.Length;

        /// <inheritdoc />
        public int Encode(ReadOnlyByteSpan payload, ByteSpan destination)
        {
            int totalLength = _prefixSize + payload.Length + _trailingChecksumWidth + _trailer.Length;
            if (totalLength > _maxFrameLength)
                throw new ArgumentOutOfRangeException(nameof(payload), $"Encoded length {totalLength}B exceeds MaxFrameLength {_maxFrameLength}B.");
            if (destination.Length < totalLength)
                throw new ArgumentException($"Destination ({destination.Length}B) smaller than {totalLength}B.", nameof(destination));

            var frame = destination.Slice(0, totalLength);
            if (_padByte != 0) frame.Fill(_padByte); else frame.Clear();

            if (_syncHeader.Length > 0)
            {
                int copyLen = Math.Min(_syncHeader.Length, totalLength);
                _syncHeader.AsSpan(0, copyLen).CopyTo(frame);
            }

            long rawLength = totalLength - (long)_lengthAdjustment;
            if (rawLength < 0)
                throw new InvalidOperationException($"Computed negative raw length ({rawLength}) for LengthAdjustment={_lengthAdjustment}.");

            switch (_lengthFieldSize)
            {
                case 1:
                    if (rawLength > byte.MaxValue)
                        throw new OverflowException($"Raw length {rawLength} overflows 1-byte length field.");
                    frame[_lengthFieldOffset] = (byte)rawLength;
                    break;
                case 2:
                    if (rawLength > ushort.MaxValue)
                        throw new OverflowException($"Raw length {rawLength} overflows 2-byte length field.");
                    BinarySpanPrimitives.WriteUInt16(frame, _lengthFieldOffset, (ushort)rawLength, _lengthEndianness);
                    break;
                case 4:
                    if (rawLength > uint.MaxValue)
                        throw new OverflowException($"Raw length {rawLength} overflows 4-byte length field.");
                    BinarySpanPrimitives.WriteUInt32(frame, _lengthFieldOffset, (uint)rawLength, _lengthEndianness);
                    break;
            }

            if (!payload.IsEmpty)
            {
                payload.CopyTo(frame.Slice(_prefixSize, payload.Length));
            }

            if (_trailer.Length > 0)
            {
                _trailer.AsSpan().CopyTo(frame.Slice(totalLength - _trailer.Length, _trailer.Length));
            }

            if (_checksum.HasValue)
            {
                _checksum.Value.Apply(frame);
            }

            return totalLength;
        }
    }
}
