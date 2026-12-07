using System;
using SerialForge.Core.Checksums;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>Encoder paired with <see cref="FixedLengthFrameDecoder"/>.</summary>
    public sealed class FixedLengthFrameEncoder : IFrameEncoder
    {
        private readonly int _frameLength;
        private readonly byte[] _syncHeader;
        private readonly byte _padByte;
        private readonly ChecksumSpec? _checksum;
        private readonly int _maxPayloadLength;

        /// <summary>Initializes a new fixed-length frame encoder.</summary>
        public FixedLengthFrameEncoder(FixedLengthOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.FrameLength <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "FrameLength must be positive.");

            _frameLength = options.FrameLength;
            _syncHeader = options.SyncHeader != null && options.SyncHeader.Length > 0
                ? (byte[])options.SyncHeader.Clone()
                : ArrayCompat.EmptyBytes;
            _padByte = options.PadByte;
            _checksum = options.Checksum;

            if (_syncHeader.Length > _frameLength)
                throw new ArgumentOutOfRangeException(nameof(options), "SyncHeader cannot exceed FrameLength.");

            _maxPayloadLength = _frameLength - _syncHeader.Length;
        }

        /// <inheritdoc />
        public int GetMaxEncodedLength(int payloadLength) => _frameLength;

        /// <inheritdoc />
        public int Encode(ReadOnlyByteSpan payload, ByteSpan destination)
        {
            if (payload.Length > _maxPayloadLength)
                throw new ArgumentOutOfRangeException(nameof(payload), $"Payload {payload.Length}B exceeds capacity {_maxPayloadLength}B.");
            if (destination.Length < _frameLength)
                throw new ArgumentException($"Destination ({destination.Length}B) smaller than {_frameLength}B.", nameof(destination));

            var frame = destination.Slice(0, _frameLength);
            if (_padByte != 0) frame.Fill(_padByte); else frame.Clear();

            if (_syncHeader.Length > 0)
            {
                _syncHeader.AsSpan().CopyTo(frame);
            }

            if (!payload.IsEmpty)
            {
                payload.CopyTo(frame.Slice(_syncHeader.Length, payload.Length));
            }

            if (_checksum.HasValue)
            {
                _checksum.Value.Apply(frame);
            }

            return _frameLength;
        }
    }
}
