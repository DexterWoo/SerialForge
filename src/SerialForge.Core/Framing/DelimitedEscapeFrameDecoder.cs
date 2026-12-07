using System;
using SerialForge.Core.Checksums;

namespace SerialForge.Core.Framing
{
    /// <summary>Configuration options for <see cref="DelimitedEscapeFrameDecoder{TEscapePolicy}"/>.</summary>
    public sealed class DelimitedEscapeOptions
    {
        /// <summary>Maximum allowed raw wire frame length before emitting <see cref="FrameAnomaly.FrameOverflow"/>.</summary>
        public int MaxFrameBytes { get; set; } = 1024;

        /// <summary>Inter-byte timeout in milliseconds before flushing an unclosed frame (0 disables).</summary>
        public int InterByteTimeoutMs { get; set; } = 250;

        /// <summary>Minimum valid unescaped frame length (0 disables).</summary>
        public int MinFrameLength { get; set; }

        /// <summary>Whether start/end delimiters are retained inside <see cref="FrameView.Frame"/>.</summary>
        public bool IncludeDelimiters { get; set; } = true;

        /// <summary>When <c>true</c> and <c>StartByte == EndByte</c>, allows back-to-back frames to share a single flag byte.</summary>
        public bool AllowSingleSharedDelimiter { get; set; } = true;

        /// <summary>Optional checksum region verified against decoded frame bytes.</summary>
        public ChecksumSpec? Checksum { get; set; }

        /// <summary>Optional custom checksum validator invoked on decoded frame bytes.</summary>
        public FrameChecksumVerifier? CustomChecksumVerifier { get; set; }
    }

    /// <summary>
    /// Pooled-scratch streaming frame decoder specialized over a compile-time <typeparamref name="TEscapePolicy"/>.
    /// Supports both distinct delimiters (e.g. <c>0xF0..0xFA</c>) and shared flags (HDLC <c>0x7E</c>, SLIP <c>0xC0</c>)
    /// including single-flag back-to-back frames, abort recovery (<c>7D 7E</c>), inter-byte timeouts, and bounded frame caps.
    /// </summary>
    public sealed class DelimitedEscapeFrameDecoder<TEscapePolicy> : IFrameDecoder
        where TEscapePolicy : struct, IEscapePolicy
    {
        private enum State : byte
        {
            WaitingForStart = 0,
            InFrame = 1,
            AfterEscape = 2,
            AfterSharedEndFlag = 3
        }

        private readonly TEscapePolicy _policy;
        private readonly int _maxFrameBytes;
        private readonly int _interByteTimeoutMs;
        private readonly int _minFrameLength;
        private readonly bool _includeDelimiters;
        private readonly bool _allowSingleSharedDelimiter;
        private readonly ChecksumSpec? _checksum;
        private readonly FrameChecksumVerifier? _customChecksumVerifier;

        private PooledScratchBuffer _raw;
        private PooledScratchBuffer _unescaped;
        private int _escapeCount;
        private FrameAnomaly _pendingAnomaly;
        private byte _badToken;
        private State _state;
        private long _lastByteTimestampMs;
        private bool _disposed;

        /// <summary>Initializes a new delimited escape decoder using <paramref name="policy"/>.</summary>
        public DelimitedEscapeFrameDecoder(
            TEscapePolicy policy,
            DelimitedEscapeOptions? options = null)
        {
            options ??= new DelimitedEscapeOptions();
            if (options.MaxFrameBytes < 8)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxFrameBytes must be at least 8.");
            if (options.InterByteTimeoutMs < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "InterByteTimeoutMs cannot be negative.");
            if (options.MinFrameLength < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "MinFrameLength cannot be negative.");

            _policy = policy;
            _maxFrameBytes = options.MaxFrameBytes;
            _interByteTimeoutMs = options.InterByteTimeoutMs;
            _minFrameLength = options.MinFrameLength;
            _includeDelimiters = options.IncludeDelimiters;
            _allowSingleSharedDelimiter = options.AllowSingleSharedDelimiter;
            _checksum = options.Checksum;
            _customChecksumVerifier = options.CustomChecksumVerifier;

            int initialCap = Math.Min(_maxFrameBytes, 256);
            _raw = new PooledScratchBuffer(initialCap, _maxFrameBytes);
            _unescaped = new PooledScratchBuffer(initialCap, _maxFrameBytes);
        }

        /// <summary>Gets the configured escape policy.</summary>
        public TEscapePolicy Policy => _policy;

        /// <inheritdoc />
        public int SilenceTimeoutMs => _interByteTimeoutMs;

        /// <inheritdoc />
        public bool HasPartialFrame => _state == State.InFrame || _state == State.AfterEscape;

        /// <inheritdoc />
        public bool TryFlushTimeout(long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DelimitedEscapeFrameDecoder<TEscapePolicy>));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            if (_state == State.AfterSharedEndFlag)
            {
                if (_interByteTimeoutMs > 0 && nowMs - _lastByteTimestampMs >= _interByteTimeoutMs)
                {
                    ResetToIdle(State.WaitingForStart);
                }
                return false;
            }

            if (HasPartialFrame && _interByteTimeoutMs > 0 && nowMs - _lastByteTimestampMs >= _interByteTimeoutMs)
            {
                EmitCurrent(FrameAnomaly.PartialFrameTimeout, 0, validate: false, onFrame);
                ResetToIdle(State.WaitingForStart);
                return true;
            }

            return false;
        }

        /// <inheritdoc />
        public void Feed(ReadOnlySpan<byte> chunk, long nowMs, FrameCallback onFrame)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DelimitedEscapeFrameDecoder<TEscapePolicy>));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            if (chunk.IsEmpty) return;

            TryFlushTimeout(nowMs, onFrame);

            byte startByte = _policy.StartByte;
            byte endByte = _policy.EndByte;
            bool sharedDelimiter = startByte == endByte;

            for (int i = 0; i < chunk.Length; i++)
            {
                byte b = chunk[i];
                _lastByteTimestampMs = nowMs;

                switch (_state)
                {
                    case State.WaitingForStart:
                        if (b == startByte)
                        {
                            BeginFrame(b);
                        }
                        break;

                    case State.AfterSharedEndFlag:
                        if (b == startByte)
                        {
                            BeginFrame(b);
                        }
                        else
                        {
                            BeginFrame(startByte);
                            ProcessInFrameByte(b, startByte, endByte, sharedDelimiter, onFrame);
                        }
                        break;

                    case State.InFrame:
                        ProcessInFrameByte(b, startByte, endByte, sharedDelimiter, onFrame);
                        break;

                    case State.AfterEscape:
                        if (!sharedDelimiter && b == startByte)
                        {
                            EmitCurrent(FrameAnomaly.DanglingEscapeBeforeDelimiter, 0, validate: false, onFrame);
                            BeginFrame(b);
                        }
                        else if (sharedDelimiter && b == endByte)
                        {
                            EmitCurrent(FrameAnomaly.DanglingEscapeBeforeDelimiter, 0, validate: false, onFrame);
                            ResetToIdle(_allowSingleSharedDelimiter ? State.AfterSharedEndFlag : State.WaitingForStart);
                        }
                        else if (_policy.TryDecode(b, out byte restored))
                        {
                            if (!_raw.TryAppend(b) || !_unescaped.TryAppend(restored))
                            {
                                EmitCurrent(FrameAnomaly.FrameOverflow, 0, validate: false, onFrame);
                                ResetToIdle(State.WaitingForStart);
                            }
                            else
                            {
                                _escapeCount++;
                                _state = State.InFrame;
                            }
                        }
                        else
                        {
                            if (_pendingAnomaly == FrameAnomaly.None)
                            {
                                _pendingAnomaly = FrameAnomaly.InvalidEscapeToken;
                                _badToken = b;
                            }

                            bool needUnescaped = b != endByte || _includeDelimiters;
                            if (_raw.RemainingCapacity < 1 || (needUnescaped && _unescaped.RemainingCapacity < 1))
                            {
                                EmitCurrent(FrameAnomaly.FrameOverflow, _badToken, validate: false, onFrame);
                                ResetToIdle(State.WaitingForStart);
                            }
                            else
                            {
                                _raw.TryAppend(b);
                                if (needUnescaped)
                                {
                                    _unescaped.TryAppend(b);
                                }

                                if (b == endByte)
                                {
                                    EmitCurrent(_pendingAnomaly, _badToken, validate: false, onFrame);
                                    ResetToIdle(sharedDelimiter && _allowSingleSharedDelimiter ? State.AfterSharedEndFlag : State.WaitingForStart);
                                }
                                else
                                {
                                    _state = State.InFrame;
                                }
                            }
                        }
                        break;
                }
            }
        }

        /// <inheritdoc />
        public void Reset()
        {
            ResetToIdle(State.WaitingForStart);
        }

        private void ProcessInFrameByte(
            byte b,
            byte startByte,
            byte endByte,
            bool sharedDelimiter,
            FrameCallback onFrame)
        {
            if (!sharedDelimiter && b == startByte)
            {
                EmitCurrent(FrameAnomaly.TruncatedBeforeNewStart, 0, validate: false, onFrame);
                BeginFrame(b);
            }
            else if (_policy.IsEscapePrefix(b))
            {
                if (!_raw.TryAppend(b))
                {
                    EmitCurrent(FrameAnomaly.FrameOverflow, 0, validate: false, onFrame);
                    ResetToIdle(State.WaitingForStart);
                }
                else
                {
                    _state = State.AfterEscape;
                }
            }
            else if (b == endByte)
            {
                if (sharedDelimiter && _raw.Length == 1)
                {
                    BeginFrame(b);
                }
                else if (!_raw.TryAppend(b) || (_includeDelimiters && !_unescaped.TryAppend(b)))
                {
                    EmitCurrent(FrameAnomaly.FrameOverflow, 0, validate: false, onFrame);
                    ResetToIdle(State.WaitingForStart);
                }
                else
                {
                    EmitCurrent(_pendingAnomaly, _badToken, validate: true, onFrame);
                    ResetToIdle(sharedDelimiter && _allowSingleSharedDelimiter ? State.AfterSharedEndFlag : State.WaitingForStart);
                }
            }
            else
            {
                if (!_raw.TryAppend(b) || !_unescaped.TryAppend(b))
                {
                    EmitCurrent(FrameAnomaly.FrameOverflow, 0, validate: false, onFrame);
                    ResetToIdle(State.WaitingForStart);
                }
            }
        }

        private void BeginFrame(byte startByte)
        {
            _raw.Clear();
            _unescaped.Clear();
            _escapeCount = 0;
            _pendingAnomaly = FrameAnomaly.None;
            _badToken = 0;
            _raw.TryAppend(startByte);
            if (_includeDelimiters)
            {
                _unescaped.TryAppend(startByte);
            }
            _state = State.InFrame;
        }

        private void ResetToIdle(State nextState)
        {
            _raw.Clear();
            _unescaped.Clear();
            _escapeCount = 0;
            _pendingAnomaly = FrameAnomaly.None;
            _badToken = 0;
            _state = nextState;
        }

        private void EmitCurrent(FrameAnomaly anomaly, byte badToken, bool validate, FrameCallback onFrame)
        {
            var rawSpan = _raw.AsSpan();
            var frameSpan = _unescaped.AsSpan();

            if (validate && anomaly == FrameAnomaly.None)
            {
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
            }

            bool distinct = !_includeDelimiters || _escapeCount > 0 || anomaly != FrameAnomaly.None || rawSpan.Length != frameSpan.Length;
            var view = distinct
                ? new FrameView(rawSpan, frameSpan, anomaly, badToken, _escapeCount)
                : new FrameView(frameSpan, anomaly, badToken, _escapeCount);

            onFrame(in view);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _raw.Dispose();
            _unescaped.Dispose();
        }
    }
}
