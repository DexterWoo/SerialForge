using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>Configuration options for <see cref="LengthPrefixedFrameDecoder"/> and <see cref="LengthPrefixedFrameEncoder"/>.</summary>
    public sealed class LengthPrefixedOptions
    {
        /// <summary>Optional sync header bytes required at the start of every frame.</summary>
        public byte[] SyncHeader { get; set; } = ArrayCompat.EmptyBytes;

        /// <summary>Optional fixed trailer bytes expected at the end of every frame.</summary>
        public byte[] Trailer { get; set; } = ArrayCompat.EmptyBytes;

        /// <summary>Zero-based byte offset of the length field within the wire frame.</summary>
        public int LengthFieldOffset { get; set; }

        /// <summary>Size in bytes of the length field (1, 2, or 4).</summary>
        public int LengthFieldSize { get; set; } = 1;

        /// <summary>Endianness of multi-byte length fields.</summary>
        public Endianness LengthEndianness { get; set; } = Endianness.Little;

        /// <summary>
        /// Added to the raw integer read at <see cref="LengthFieldOffset"/> to compute the total wire frame length:
        /// <c>totalFrameLength = rawLength + LengthAdjustment</c>.
        /// </summary>
        public int LengthAdjustment { get; set; }

        /// <summary>Minimum allowed total frame length in bytes.</summary>
        public int MinFrameLength { get; set; }

        /// <summary>Maximum allowed total frame length in bytes.</summary>
        public int MaxFrameLength { get; set; } = 1024;

        /// <summary>Inter-byte timeout in milliseconds before flushing a partial frame (0 disables).</summary>
        public int InterByteTimeoutMs { get; set; } = 250;

        /// <summary>Padding byte used by <see cref="LengthPrefixedFrameEncoder"/> for header gaps.</summary>
        public byte PadByte { get; set; }

        /// <summary>Optional checksum specification verified against candidate frames.</summary>
        public ChecksumSpec? Checksum { get; set; }

        /// <summary>Optional custom checksum validator invoked on candidate frames.</summary>
        public FrameChecksumVerifier? CustomChecksumVerifier { get; set; }

        /// <summary>When <c>true</c>, advances by 1 byte on checksum or trailer failure to resynchronize on false sync headers.</summary>
        public bool ResyncOnChecksumFailure { get; set; } = true;
    }

    /// <summary>
    /// Streaming decoder for binary protocols framed by an optional sync header + 1/2/4-byte length field + payload + optional checksum.
    /// Automatically resynchronizes across leading noise, corrupt lengths, false sync bytes, and partial-frame timeouts.
    /// </summary>
    public sealed class LengthPrefixedFrameDecoder : IFrameDecoder
    {
        private readonly byte[] _syncHeader;
        private readonly byte[] _trailer;
        private readonly int _lengthFieldOffset;
        private readonly int _lengthFieldSize;
        private readonly Endianness _lengthEndianness;
        private readonly int _lengthAdjustment;
        private readonly int _headerAndLengthEnd;
        private readonly int _minFrameLength;
        private readonly int _maxFrameLength;
        private readonly int _interByteTimeoutMs;
        private readonly ChecksumSpec? _checksum;
        private readonly FrameChecksumVerifier? _customChecksumVerifier;
        private readonly bool _resyncOnChecksumFailure;

        private PooledScratchBuffer _buf;
        private long _lastByteTimestampMs;
        private bool _disposed;

        /// <summary>Initializes a new length-prefixed frame decoder.</summary>
        public LengthPrefixedFrameDecoder(LengthPrefixedOptions? options = null)
        {
            options ??= new LengthPrefixedOptions();
            if (options.LengthFieldSize != 1 && options.LengthFieldSize != 2 && options.LengthFieldSize != 4)
                throw new ArgumentOutOfRangeException(nameof(options), "LengthFieldSize must be 1, 2, or 4.");
            if (options.LengthFieldOffset < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "LengthFieldOffset cannot be negative.");
            if (options.InterByteTimeoutMs < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "InterByteTimeoutMs cannot be negative.");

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
            _headerAndLengthEnd = _lengthFieldOffset + _lengthFieldSize;
            _minFrameLength = Math.Max(options.MinFrameLength, _headerAndLengthEnd + _trailer.Length);
            _maxFrameLength = options.MaxFrameLength;

            if (_maxFrameLength < _minFrameLength)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxFrameLength must be >= MinFrameLength and LengthFieldOffset + LengthFieldSize.");

            _interByteTimeoutMs = options.InterByteTimeoutMs;
            _checksum = options.Checksum;
            _customChecksumVerifier = options.CustomChecksumVerifier;
            _resyncOnChecksumFailure = options.ResyncOnChecksumFailure;

            _buf = new PooledScratchBuffer(Math.Min(_maxFrameLength, 256), _maxFrameLength);
        }

        /// <inheritdoc />
        public int SilenceTimeoutMs => _interByteTimeoutMs;

        /// <inheritdoc />
        public bool HasPartialFrame => _buf.Length > 0;

        /// <inheritdoc />
        public bool TryFlushTimeout(long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LengthPrefixedFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            if (_buf.Length > 0 && _interByteTimeoutMs > 0 && nowMs - _lastByteTimestampMs >= _interByteTimeoutMs)
            {
                var view = new FrameView(_buf.AsSpan(), FrameAnomaly.PartialFrameTimeout);
                onFrame(in view);
                _buf.Clear();
                return true;
            }
            return false;
        }

        /// <inheritdoc />
        public void Feed(ReadOnlyByteSpan chunk, long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LengthPrefixedFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));
            if (chunk.IsEmpty) return;

            TryFlushTimeout(nowMs, onFrame);

            int offset = 0;
            while (offset < chunk.Length)
            {
                int space = _maxFrameLength - _buf.Length;
                if (space <= 0)
                {
                    var overflow = new FrameView(_buf.AsSpan(), FrameAnomaly.FrameOverflow);
                    onFrame(in overflow);
                    _buf.Clear();
                    space = _maxFrameLength;
                }

                int take = Math.Min(space, chunk.Length - offset);
                _buf.AppendUnchecked(chunk.Slice(offset, take));
                offset += take;
                _lastByteTimestampMs = nowMs;

                DrainFrames(onFrame);
            }
        }

        /// <inheritdoc />
        public void Reset() => _buf.Clear();

        private void DrainFrames(FrameCallback onFrame)
        {
            while (_buf.Length > 0)
            {
                if (_syncHeader.Length > 0 && !AlignToSyncHeader())
                {
                    break;
                }

                if (_buf.Length < _headerAndLengthEnd)
                {
                    break;
                }

                long totalLenLong = ReadRawLength(_buf.AsSpan()) + (long)_lengthAdjustment;
                if (totalLenLong < _minFrameLength || totalLenLong > _maxFrameLength)
                {
                    int reportLen = Math.Min(_buf.Length, _headerAndLengthEnd);
                    var invalid = new FrameView(_buf.Slice(0, reportLen), FrameAnomaly.InvalidLength);
                    onFrame(in invalid);
                    _buf.RemovePrefix(1);
                    continue;
                }

                int totalLen = (int)totalLenLong;
                if (_buf.Length < totalLen)
                {
                    break;
                }

                var candidate = _buf.Slice(0, totalLen);
                if (_trailer.Length > 0 &&
                    !candidate.Slice(totalLen - _trailer.Length, _trailer.Length).SequenceEqual(_trailer))
                {
                    var badTrailer = new FrameView(candidate, FrameAnomaly.InvalidTrailer);
                    onFrame(in badTrailer);
                    _buf.RemovePrefix(_resyncOnChecksumFailure ? 1 : totalLen);
                    continue;
                }

                bool checksumOk =
                    (!_checksum.HasValue || _checksum.Value.Verify(candidate)) &&
                    (_customChecksumVerifier == null || _customChecksumVerifier(candidate));

                if (checksumOk)
                {
                    var valid = new FrameView(candidate);
                    onFrame(in valid);
                    _buf.RemovePrefix(totalLen);
                }
                else
                {
                    var bad = new FrameView(candidate, FrameAnomaly.ChecksumMismatch);
                    onFrame(in bad);
                    _buf.RemovePrefix(_resyncOnChecksumFailure ? 1 : totalLen);
                }
            }
        }

        private bool AlignToSyncHeader()
        {
            var span = _buf.AsSpan();
            int idx = span.IndexOf(_syncHeader);
            if (idx >= 0)
            {
                if (idx > 0)
                {
                    _buf.RemovePrefix(idx);
                }
                return true;
            }

            // Retain only the longest suffix of buffered bytes that matches a prefix of SyncHeader.
            int keep = 0;
            int maxCheck = Math.Min(span.Length, _syncHeader.Length - 1);
            for (int len = maxCheck; len >= 1; len--)
            {
                if (span.Slice(span.Length - len, len).SequenceEqual(_syncHeader.AsSpan(0, len)))
                {
                    keep = len;
                    break;
                }
            }

            if (keep == 0)
            {
                _buf.Clear();
            }
            else if (keep < span.Length)
            {
                _buf.RemovePrefix(span.Length - keep);
            }
            return false;
        }

        private long ReadRawLength(ReadOnlyByteSpan framePrefix)
        {
            switch (_lengthFieldSize)
            {
                case 1:
                    return framePrefix[_lengthFieldOffset];
                case 2:
                    return BinarySpanPrimitives.ReadUInt16(framePrefix, _lengthFieldOffset, _lengthEndianness);
                case 4:
                    return BinarySpanPrimitives.ReadUInt32(framePrefix, _lengthFieldOffset, _lengthEndianness);
                default:
                    return 0;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _buf.Dispose();
        }
    }
}
