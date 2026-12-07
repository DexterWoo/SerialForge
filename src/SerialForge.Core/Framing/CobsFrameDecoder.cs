using System;
using SerialForge.Core.Checksums;

namespace SerialForge.Core.Framing
{
    /// <summary>Configuration options for <see cref="CobsFrameDecoder"/>.</summary>
    public sealed class CobsOptions
    {
        /// <summary>Wire packet delimiter byte (defaults to <c>0x00</c>).</summary>
        public byte Delimiter { get; set; } = 0x00;

        /// <summary>Maximum allowed raw COBS wire frame length before emitting <see cref="FrameAnomaly.FrameOverflow"/>.</summary>
        public int MaxFrameBytes { get; set; } = 1024;

        /// <summary>Inter-byte timeout in milliseconds before flushing a partial frame (0 disables).</summary>
        public int InterByteTimeoutMs { get; set; } = 250;

        /// <summary>Minimum valid decoded payload length (0 disables).</summary>
        public int MinFrameLength { get; set; }

        /// <summary>Optional checksum specification verified against the decoded COBS payload.</summary>
        public ChecksumSpec? Checksum { get; set; }

        /// <summary>Optional custom checksum validator invoked on the decoded COBS payload.</summary>
        public FrameChecksumVerifier? CustomChecksumVerifier { get; set; }
    }

    /// <summary>
    /// Streaming decoder for Consistent Overhead Byte Stuffing (COBS) frames separated by <see cref="CobsOptions.Delimiter"/>.
    /// </summary>
    public sealed class CobsFrameDecoder : IFrameDecoder
    {
        private readonly byte _delimiter;
        private readonly int _maxFrameBytes;
        private readonly int _interByteTimeoutMs;
        private readonly int _minFrameLength;
        private readonly ChecksumSpec? _checksum;
        private readonly FrameChecksumVerifier? _customChecksumVerifier;

        private PooledScratchBuffer _raw;
        private PooledScratchBuffer _decoded;
        private long _lastByteTimestampMs;
        private bool _disposed;

        /// <summary>Initializes a new COBS frame decoder.</summary>
        public CobsFrameDecoder(CobsOptions? options = null)
        {
            options ??= new CobsOptions();
            if (options.MaxFrameBytes < 8)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxFrameBytes must be at least 8.");
            if (options.InterByteTimeoutMs < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "InterByteTimeoutMs cannot be negative.");

            _delimiter = options.Delimiter;
            _maxFrameBytes = options.MaxFrameBytes;
            _interByteTimeoutMs = options.InterByteTimeoutMs;
            _minFrameLength = options.MinFrameLength;
            _checksum = options.Checksum;
            _customChecksumVerifier = options.CustomChecksumVerifier;

            int initialCap = Math.Min(_maxFrameBytes, 256);
            _raw = new PooledScratchBuffer(initialCap, _maxFrameBytes);
            _decoded = new PooledScratchBuffer(initialCap, _maxFrameBytes);
        }

        /// <inheritdoc />
        public int SilenceTimeoutMs => _interByteTimeoutMs;
        /// <inheritdoc />
        public bool HasPartialFrame => _raw.Length > 0;

        /// <inheritdoc />
        public bool TryFlushTimeout(long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CobsFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            if (_raw.Length > 0 && _interByteTimeoutMs > 0 && nowMs - _lastByteTimestampMs >= _interByteTimeoutMs)
            {
                var view = new FrameView(_raw.AsSpan(), ReadOnlySpan<byte>.Empty, FrameAnomaly.PartialFrameTimeout);
                onFrame(in view);
                _raw.Clear();
                return true;
            }
            return false;
        }

        /// <inheritdoc />
        public void Feed(ReadOnlySpan<byte> chunk, long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CobsFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));
            if (chunk.IsEmpty) return;

            TryFlushTimeout(nowMs, onFrame);

            for (int i = 0; i < chunk.Length; i++)
            {
                byte b = chunk[i];
                _lastByteTimestampMs = nowMs;

                if (b == _delimiter)
                {
                    if (_raw.Length == 0)
                    {
                        continue;
                    }

                    bool decodedOk = TryDecodeCobs(_raw.AsSpan());
                    if (!_raw.TryAppend(b))
                    {
                        var overflow = new FrameView(_raw.AsSpan(), ReadOnlySpan<byte>.Empty, FrameAnomaly.FrameOverflow);
                        onFrame(in overflow);
                        _raw.Clear();
                        _decoded.Clear();
                        continue;
                    }

                    var rawWire = _raw.AsSpan();
                    if (!decodedOk)
                    {
                        var bad = new FrameView(rawWire, ReadOnlySpan<byte>.Empty, FrameAnomaly.InvalidCobsEncoding);
                        onFrame(in bad);
                    }
                    else
                    {
                        var frameSpan = _decoded.AsSpan();
                        FrameAnomaly anomaly = FrameAnomaly.None;
                        if (_minFrameLength > 0 && frameSpan.Length < _minFrameLength)
                        {
                            anomaly = FrameAnomaly.FrameTooShort;
                        }
                        else if (_checksum.HasValue && !_checksum.Value.Verify(frameSpan))
                        {
                            anomaly = FrameAnomaly.ChecksumMismatch;
                        }
                        else if (_customChecksumVerifier != null && !_customChecksumVerifier(frameSpan))
                        {
                            anomaly = FrameAnomaly.ChecksumMismatch;
                        }

                        var view = new FrameView(rawWire, frameSpan, anomaly);
                        onFrame(in view);
                    }

                    _raw.Clear();
                    _decoded.Clear();
                    continue;
                }

                if (!_raw.TryAppend(b))
                {
                    var overflow = new FrameView(_raw.AsSpan(), ReadOnlySpan<byte>.Empty, FrameAnomaly.FrameOverflow);
                    onFrame(in overflow);
                    _raw.Clear();
                    _decoded.Clear();
                }
            }
        }

        /// <inheritdoc />
        public void Reset()
        {
            _raw.Clear();
            _decoded.Clear();
        }

        private bool TryDecodeCobs(ReadOnlySpan<byte> encoded)
        {
            _decoded.Clear();
            int pos = 0;
            while (pos < encoded.Length)
            {
                byte code = (byte)(encoded[pos++] ^ _delimiter);
                if (code == 0) return false;

                int copyCount = code - 1;
                if (pos + copyCount > encoded.Length) return false;

                for (int k = 0; k < copyCount; k++)
                {
                    byte val = (byte)(encoded[pos++] ^ _delimiter);
                    if (val == 0) return false;
                    if (!_decoded.TryAppend(val)) return false;
                }

                if (pos < encoded.Length && code < 0xFF)
                {
                    if (!_decoded.TryAppend(0)) return false;
                }
            }
            return true;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _raw.Dispose();
            _decoded.Dispose();
        }
    }
}
