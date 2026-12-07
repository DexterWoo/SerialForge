using System;
using SerialForge.Core.Checksums;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Framing
{
    /// <summary>Configuration options for <see cref="DelimiterFrameDecoder"/>.</summary>
    public sealed class DelimiterFrameOptions
    {
        /// <summary>Optional multi-byte start delimiter (empty matches immediately until <see cref="EndDelimiter"/>).</summary>
        public byte[] StartDelimiter { get; set; } = ArrayCompat.EmptyBytes;

        /// <summary>Required multi-byte end delimiter terminating each frame (defaults to <c>\n</c>).</summary>
        public byte[] EndDelimiter { get; set; } = new byte[] { (byte)'\n' };

        /// <summary>Whether delimiter bytes are retained inside <see cref="FrameView.Frame"/>.</summary>
        public bool IncludeDelimiters { get; set; }

        /// <summary>When <c>true</c>, valid empty frames (such as leading <c>\r\n</c> lines on AT modems) are ignored.</summary>
        public bool IgnoreEmptyFrames { get; set; }

        /// <summary>Maximum allowed raw wire frame length before emitting <see cref="FrameAnomaly.FrameOverflow"/>.</summary>
        public int MaxFrameBytes { get; set; } = 1024;

        /// <summary>Inter-byte timeout in milliseconds before flushing a partial frame (0 disables).</summary>
        public int InterByteTimeoutMs { get; set; } = 250;

        /// <summary>Minimum valid decoded frame length (0 disables).</summary>
        public int MinFrameLength { get; set; }

        /// <summary>Optional checksum specification verified against decoded frame bytes.</summary>
        public ChecksumSpec? Checksum { get; set; }

        /// <summary>Optional custom checksum validator invoked on decoded frame bytes.</summary>
        public FrameChecksumVerifier? CustomChecksumVerifier { get; set; }
    }

    /// <summary>
    /// Streaming decoder for multi-byte delimiter protocols (e.g. ASCII <c>AT\r\n</c>, <c>$...\r\n</c>, <c>AA 55 .. 0D 0A</c>).
    /// </summary>
    public sealed class DelimiterFrameDecoder : IFrameDecoder
    {
        private readonly byte[] _startDelimiter;
        private readonly byte[] _endDelimiter;
        private readonly bool _hasStartDelimiter;
        private readonly bool _distinctStartAndEnd;
        private readonly bool _includeDelimiters;
        private readonly bool _ignoreEmptyFrames;
        private readonly int _maxFrameBytes;
        private readonly int _interByteTimeoutMs;
        private readonly int _minFrameLength;
        private readonly ChecksumSpec? _checksum;
        private readonly FrameChecksumVerifier? _customChecksumVerifier;

        private PooledScratchBuffer _buf;
        private bool _inFrame;
        private long _lastByteTimestampMs;
        private bool _disposed;

        /// <summary>Initializes a new delimiter frame decoder.</summary>
        public DelimiterFrameDecoder(DelimiterFrameOptions? options = null)
        {
            options ??= new DelimiterFrameOptions();
            if (options.EndDelimiter == null || options.EndDelimiter.Length == 0)
                throw new ArgumentException("EndDelimiter must contain at least 1 byte.", nameof(options));
            if (options.MaxFrameBytes < 8)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxFrameBytes must be at least 8.");
            if (options.InterByteTimeoutMs < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "InterByteTimeoutMs cannot be negative.");

            _startDelimiter = options.StartDelimiter != null && options.StartDelimiter.Length > 0
                ? (byte[])options.StartDelimiter.Clone()
                : ArrayCompat.EmptyBytes;
            _endDelimiter = (byte[])options.EndDelimiter.Clone();
            _hasStartDelimiter = _startDelimiter.Length > 0;
            _distinctStartAndEnd = _hasStartDelimiter && !_startDelimiter.AsSpan().SequenceEqual(_endDelimiter);
            _includeDelimiters = options.IncludeDelimiters;
            _ignoreEmptyFrames = options.IgnoreEmptyFrames;
            _maxFrameBytes = options.MaxFrameBytes;
            _interByteTimeoutMs = options.InterByteTimeoutMs;
            _minFrameLength = options.MinFrameLength;
            _checksum = options.Checksum;
            _customChecksumVerifier = options.CustomChecksumVerifier;

            if (_maxFrameBytes < _startDelimiter.Length + _endDelimiter.Length)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxFrameBytes too small for configured delimiters.");

            _buf = new PooledScratchBuffer(Math.Min(_maxFrameBytes, 256), _maxFrameBytes);
            _inFrame = !_hasStartDelimiter;
        }

        /// <inheritdoc />
        public int SilenceTimeoutMs => _interByteTimeoutMs;
        /// <inheritdoc />
        public bool HasPartialFrame => _inFrame && _buf.Length > 0;

        /// <inheritdoc />
        public bool TryFlushTimeout(long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DelimiterFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            if (HasPartialFrame && _interByteTimeoutMs > 0 && nowMs - _lastByteTimestampMs >= _interByteTimeoutMs)
            {
                EmitCurrent(FrameAnomaly.PartialFrameTimeout, validate: false, includeEndDelimiterBytes: 0, onFrame);
                ResetState();
                return true;
            }
            return false;
        }

        /// <inheritdoc />
        public void Feed(ReadOnlyByteSpan chunk, long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DelimiterFrameDecoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));
            if (chunk.IsEmpty) return;

            TryFlushTimeout(nowMs, onFrame);

            for (int i = 0; i < chunk.Length; i++)
            {
                byte b = chunk[i];
                _lastByteTimestampMs = nowMs;

                if (!_inFrame)
                {
                    _buf.TryAppend(b);
                    TrimToStartPrefix();
                    if (_buf.Length == _startDelimiter.Length)
                    {
                        _inFrame = true;
                    }
                    continue;
                }

                if (!_buf.TryAppend(b))
                {
                    EmitCurrent(FrameAnomaly.FrameOverflow, validate: false, includeEndDelimiterBytes: 0, onFrame);
                    ResetState();
                    continue;
                }

                var span = _buf.AsSpan();
                int bodyAndEndLen = span.Length - _startDelimiter.Length;
                if (bodyAndEndLen >= _endDelimiter.Length &&
                    span.Slice(span.Length - _endDelimiter.Length, _endDelimiter.Length).SequenceEqual(_endDelimiter))
                {
                    EmitCurrent(FrameAnomaly.None, validate: true, includeEndDelimiterBytes: _endDelimiter.Length, onFrame);
                    ResetState();
                    continue;
                }

                if (_distinctStartAndEnd &&
                    bodyAndEndLen >= _startDelimiter.Length &&
                    span.Slice(span.Length - _startDelimiter.Length, _startDelimiter.Length).SequenceEqual(_startDelimiter))
                {
                    var brokenRaw = span.Slice(0, span.Length - _startDelimiter.Length);
                    var brokenFrame = _includeDelimiters
                        ? brokenRaw
                        : (brokenRaw.Length >= _startDelimiter.Length
                            ? brokenRaw.Slice(_startDelimiter.Length)
                            : ReadOnlyByteSpan.Empty);
                    var view = _includeDelimiters
                        ? new FrameView(brokenFrame, FrameAnomaly.TruncatedBeforeNewStart)
                        : new FrameView(brokenRaw, brokenFrame, FrameAnomaly.TruncatedBeforeNewStart);
                    onFrame(in view);

                    _buf.RemovePrefix(span.Length - _startDelimiter.Length);
                    _inFrame = true;
                }
            }
        }

        /// <inheritdoc />
        public void Reset() => ResetState();

        private void TrimToStartPrefix()
        {
            while (_buf.Length > 0)
            {
                var span = _buf.AsSpan();
                if (_startDelimiter.AsSpan(0, span.Length).SequenceEqual(span))
                {
                    return;
                }
                _buf.RemovePrefix(1);
            }
        }

        private void ResetState()
        {
            _buf.Clear();
            _inFrame = !_hasStartDelimiter;
        }

        private void EmitCurrent(FrameAnomaly anomaly, bool validate, int includeEndDelimiterBytes, FrameCallback onFrame)
        {
            var raw = _buf.AsSpan();
            int startLen = _startDelimiter.Length;
            int bodyLen = raw.Length - startLen - includeEndDelimiterBytes;
            if (validate && anomaly == FrameAnomaly.None && _ignoreEmptyFrames && bodyLen <= 0)
            {
                return;
            }

            ReadOnlyByteSpan frame;
            if (_includeDelimiters)
            {
                frame = raw;
            }
            else
            {
                frame = bodyLen > 0 ? raw.Slice(startLen, bodyLen) : ReadOnlyByteSpan.Empty;
            }

            if (validate && anomaly == FrameAnomaly.None)
            {
                if (_minFrameLength > 0 && frame.Length < _minFrameLength)
                {
                    anomaly = FrameAnomaly.FrameTooShort;
                }
                else if (_checksum.HasValue && !_checksum.Value.Verify(frame))
                {
                    anomaly = FrameAnomaly.ChecksumMismatch;
                }
                else if (_customChecksumVerifier != null && !_customChecksumVerifier(frame))
                {
                    anomaly = FrameAnomaly.ChecksumMismatch;
                }
            }

            bool distinct = !_includeDelimiters || anomaly != FrameAnomaly.None || raw.Length != frame.Length;
            var view = distinct ? new FrameView(raw, frame, anomaly) : new FrameView(frame, anomaly);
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
