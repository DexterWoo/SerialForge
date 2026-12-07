using System;
using SerialForge.Core.Checksums;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>Configuration options for <see cref="FixedLengthFrameDecoder"/> and <see cref="FixedLengthFrameEncoder"/>.</summary>
    public sealed class FixedLengthOptions
    {
        /// <summary>Fixed wire length of every frame in bytes.</summary>
        public int FrameLength { get; set; }

        /// <summary>Optional sync header bytes required at the start of every frame.</summary>
        public byte[] SyncHeader { get; set; } = ArrayCompat.EmptyBytes;

        /// <summary>Inter-byte timeout in milliseconds before flushing a partial frame (0 disables).</summary>
        public int InterByteTimeoutMs { get; set; } = 250;

        /// <summary>Padding byte used by <see cref="FixedLengthFrameEncoder"/> to fill trailing space.</summary>
        public byte PadByte { get; set; }

        /// <summary>Optional checksum specification verified against each fixed frame.</summary>
        public ChecksumSpec? Checksum { get; set; }

        /// <summary>Optional custom checksum validator invoked on each fixed frame.</summary>
        public FrameChecksumVerifier? CustomChecksumVerifier { get; set; }

        /// <summary>When <c>true</c>, advances by 1 byte on checksum failure to resynchronize on false sync headers.</summary>
        public bool ResyncOnChecksumFailure { get; set; } = true;
    }

    /// <summary>
    /// Streaming decoder for fixed-length binary frames with optional sync header alignment and checksum validation.
    /// </summary>
    public sealed class FixedLengthFrameDecoder : IFrameDecoder
    {
        private readonly int _frameLength;
        private readonly byte[] _syncHeader;
        private readonly int _interByteTimeoutMs;
        private readonly ChecksumSpec? _checksum;
        private readonly FrameChecksumVerifier? _customChecksumVerifier;
        private readonly bool _resyncOnChecksumFailure;

        private PooledScratchBuffer _buf;
        private long _lastByteTimestampMs;
        private bool _disposed;

        /// <summary>Initializes a new fixed-length frame decoder.</summary>
        public FixedLengthFrameDecoder(FixedLengthOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.FrameLength <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "FrameLength must be positive.");
            if (options.InterByteTimeoutMs < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "InterByteTimeoutMs cannot be negative.");

            _syncHeader = options.SyncHeader != null && options.SyncHeader.Length > 0
                ? (byte[])options.SyncHeader.Clone()
                : ArrayCompat.EmptyBytes;

            if (_syncHeader.Length > options.FrameLength)
                throw new ArgumentOutOfRangeException(nameof(options), "SyncHeader cannot exceed FrameLength.");

            _frameLength = options.FrameLength;
            _interByteTimeoutMs = options.InterByteTimeoutMs;
            _checksum = options.Checksum;
            _customChecksumVerifier = options.CustomChecksumVerifier;
            _resyncOnChecksumFailure = options.ResyncOnChecksumFailure;

            _buf = new PooledScratchBuffer(Math.Min(_frameLength, 256), _frameLength);
        }

        /// <inheritdoc />
        public int SilenceTimeoutMs => _interByteTimeoutMs;
        /// <inheritdoc />
        public bool HasPartialFrame => _buf.Length > 0;

        /// <inheritdoc />
        public bool TryFlushTimeout(long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FixedLengthFrameDecoder));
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
            if (_disposed) throw new ObjectDisposedException(nameof(FixedLengthFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));
            if (chunk.IsEmpty) return;

            TryFlushTimeout(nowMs, onFrame);

            int offset = 0;
            while (offset < chunk.Length)
            {
                int space = _frameLength - _buf.Length;
                if (space <= 0)
                {
                    DrainFrames(onFrame);
                    space = _frameLength - _buf.Length;
                    if (space <= 0)
                    {
                        _buf.Clear();
                        space = _frameLength;
                    }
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

                if (_buf.Length < _frameLength)
                {
                    break;
                }

                var candidate = _buf.Slice(0, _frameLength);
                bool checksumOk =
                    (!_checksum.HasValue || _checksum.Value.Verify(candidate)) &&
                    (_customChecksumVerifier == null || _customChecksumVerifier(candidate));

                if (checksumOk)
                {
                    var valid = new FrameView(candidate);
                    onFrame(in valid);
                    _buf.RemovePrefix(_frameLength);
                }
                else
                {
                    var bad = new FrameView(candidate, FrameAnomaly.ChecksumMismatch);
                    onFrame(in bad);
                    _buf.RemovePrefix(_resyncOnChecksumFailure ? 1 : _frameLength);
                }
            }
        }

        private bool AlignToSyncHeader()
        {
            var span = _buf.AsSpan();
            int idx = span.IndexOf(_syncHeader);
            if (idx >= 0)
            {
                if (idx > 0) _buf.RemovePrefix(idx);
                return true;
            }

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

            if (keep == 0) _buf.Clear();
            else if (keep < span.Length) _buf.RemovePrefix(span.Length - keep);
            return false;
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
