using System;
using SerialForge.Core.Checksums;

namespace SerialForge.Core.Framing
{
    /// <summary>Configuration options for <see cref="IdleGapFrameDecoder"/>.</summary>
    public sealed class IdleGapOptions
    {
        /// <summary>Silent interval in milliseconds marking frame boundaries (must be positive).</summary>
        public int IdleGapMs { get; set; } = 20;

        /// <summary>Maximum allowed frame length before emitting <see cref="FrameAnomaly.FrameOverflow"/>.</summary>
        public int MaxFrameBytes { get; set; } = 1024;

        /// <summary>Minimum valid frame length in bytes (must be between 1 and <see cref="MaxFrameBytes"/>).</summary>
        public int MinFrameLength { get; set; } = 1;

        /// <summary>Optional checksum specification verified once the idle gap completes the frame.</summary>
        public ChecksumSpec? Checksum { get; set; }

        /// <summary>Optional custom checksum validator invoked once the idle gap completes the frame.</summary>
        public FrameChecksumVerifier? CustomChecksumVerifier { get; set; }
    }

    /// <summary>
    /// Streaming decoder for inter-frame silence / idle-gap protocols (such as Modbus RTU 3.5T framing).
    /// Emits a frame once <see cref="IdleGapOptions.IdleGapMs"/> elapses without incoming bytes.
    /// </summary>
    public sealed class IdleGapFrameDecoder : IFrameDecoder
    {
        private readonly int _idleGapMs;
        private readonly int _maxFrameBytes;
        private readonly int _minFrameLength;
        private readonly ChecksumSpec? _checksum;
        private readonly FrameChecksumVerifier? _customChecksumVerifier;

        private PooledScratchBuffer _buf;
        private long _lastByteTimestampMs;
        private bool _disposed;

        /// <summary>Initializes a new idle-gap frame decoder.</summary>
        public IdleGapFrameDecoder(IdleGapOptions? options = null)
        {
            options ??= new IdleGapOptions();
            if (options.IdleGapMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "IdleGapMs must be positive.");
            if (options.MaxFrameBytes < 8)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxFrameBytes must be at least 8.");
            if (options.MinFrameLength < 1)
                throw new ArgumentOutOfRangeException(nameof(options), "MinFrameLength must be at least 1.");
            if (options.MinFrameLength > options.MaxFrameBytes)
                throw new ArgumentOutOfRangeException(nameof(options), "MinFrameLength cannot exceed MaxFrameBytes.");

            _idleGapMs = options.IdleGapMs;
            _maxFrameBytes = options.MaxFrameBytes;
            _minFrameLength = options.MinFrameLength;
            _checksum = options.Checksum;
            _customChecksumVerifier = options.CustomChecksumVerifier;

            _buf = new PooledScratchBuffer(Math.Min(_maxFrameBytes, 256), _maxFrameBytes);
        }

        /// <inheritdoc />
        public int SilenceTimeoutMs => _idleGapMs;
        /// <inheritdoc />
        public bool HasPartialFrame => _buf.Length > 0;

        /// <inheritdoc />
        public bool TryFlushTimeout(long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(IdleGapFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            if (_buf.Length > 0 && nowMs - _lastByteTimestampMs >= _idleGapMs)
            {
                EmitBufferedFrame(onFrame);
                _buf.Clear();
                return true;
            }
            return false;
        }

        /// <inheritdoc />
        public void Feed(ReadOnlySpan<byte> chunk, long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(IdleGapFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));
            if (chunk.IsEmpty) return;

            TryFlushTimeout(nowMs, onFrame);

            int offset = 0;
            while (offset < chunk.Length)
            {
                int space = _maxFrameBytes - _buf.Length;
                if (space <= 0)
                {
                    var overflow = new FrameView(_buf.AsSpan(), FrameAnomaly.FrameOverflow);
                    onFrame(in overflow);
                    _buf.Clear();
                    space = _maxFrameBytes;
                }

                int take = Math.Min(space, chunk.Length - offset);
                _buf.AppendUnchecked(chunk.Slice(offset, take));
                offset += take;
                _lastByteTimestampMs = nowMs;

                if (_buf.Length == _maxFrameBytes && offset < chunk.Length)
                {
                    var overflow = new FrameView(_buf.AsSpan(), FrameAnomaly.FrameOverflow);
                    onFrame(in overflow);
                    _buf.Clear();
                }
            }
        }

        /// <inheritdoc />
        public void Reset() => _buf.Clear();

        private void EmitBufferedFrame(FrameCallback onFrame)
        {
            var span = _buf.AsSpan();
            FrameAnomaly anomaly = FrameAnomaly.None;
            if (span.Length < _minFrameLength)
            {
                anomaly = FrameAnomaly.FrameTooShort;
            }
            else if (_checksum.HasValue && !_checksum.Value.Verify(span))
            {
                anomaly = FrameAnomaly.ChecksumMismatch;
            }
            else if (_customChecksumVerifier != null && !_customChecksumVerifier(span))
            {
                anomaly = FrameAnomaly.ChecksumMismatch;
            }

            var view = new FrameView(span, anomaly);
            onFrame(in view);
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
