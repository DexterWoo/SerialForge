using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>Encoder paired with <see cref="DelimiterFrameDecoder"/>.</summary>
    public sealed class DelimiterFrameEncoder : IFrameEncoder
    {
        private readonly byte[] _startDelimiter;
        private readonly byte[] _endDelimiter;
        private readonly ChecksumAlgorithm _appendChecksum;
        private readonly Endianness _checksumEndianness;

        /// <summary>Initializes a new multi-byte delimiter encoder.</summary>
        public DelimiterFrameEncoder(
            byte[]? startDelimiter,
            byte[] endDelimiter,
            ChecksumAlgorithm appendChecksum = ChecksumAlgorithm.None,
            Endianness checksumEndianness = Endianness.Little)
        {
            if (endDelimiter == null || endDelimiter.Length == 0)
                throw new ArgumentException("EndDelimiter must contain at least 1 byte.", nameof(endDelimiter));
            _startDelimiter = startDelimiter != null && startDelimiter.Length > 0
                ? (byte[])startDelimiter.Clone()
                : ArrayCompat.EmptyBytes;
            _endDelimiter = (byte[])endDelimiter.Clone();
            _appendChecksum = appendChecksum;
            _checksumEndianness = checksumEndianness;
        }

        /// <inheritdoc />
        public int GetMaxEncodedLength(int payloadLength) =>
            _startDelimiter.Length + payloadLength + ChecksumAlgorithms.GetByteWidth(_appendChecksum) + _endDelimiter.Length;

        /// <inheritdoc />
        public int Encode(ReadOnlyByteSpan payload, ByteSpan destination)
        {
            int total = GetMaxEncodedLength(payload.Length);
            if (destination.Length < total)
                throw new ArgumentException($"Destination ({destination.Length}B) smaller than {total}B.", nameof(destination));

            int pos = 0;
            if (_startDelimiter.Length > 0)
            {
                _startDelimiter.AsSpan().CopyTo(destination.Slice(pos));
                pos += _startDelimiter.Length;
            }

            if (!payload.IsEmpty)
            {
                payload.CopyTo(destination.Slice(pos));
                pos += payload.Length;
            }

            int width = ChecksumAlgorithms.GetByteWidth(_appendChecksum);
            if (width > 0)
            {
                ChecksumAlgorithms.Write(_appendChecksum, payload, destination.Slice(pos, width), _checksumEndianness);
                pos += width;
            }

            _endDelimiter.AsSpan().CopyTo(destination.Slice(pos));
            pos += _endDelimiter.Length;
            return pos;
        }
    }
}
