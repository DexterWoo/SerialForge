using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;
using SerialForge.Core.Time;
using SerialForge.Core.Transport;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Thread-safe async serial and binary protocol coordinator providing background RX framing,
    /// proactive silence-timeout flushing, FIFO keyed request correlation inside the TX gate,
    /// bounded unsolicited frame queues, and fluent fault-aware polled transactions.
    /// </summary>
    public sealed class ProtocolSession : IDisposable
#if NET8_0_OR_GREATER
        , IAsyncDisposable
#endif
    {
        private sealed class PendingWaiter
        {
            public TaskCompletionSource<FrameLease> Tcs { get; } =
                new TaskCompletionSource<FrameLease>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class PredicateWaiter
        {
            public FramePredicate Match { get; }
            public FramePredicate? IsTerminal { get; }
            public int MaxFrames { get; }
            public PendingWaiter? SingleWaiter { get; }
            public TaskCompletionSource<FrameBatch>? BatchTcs { get; }
            private List<FrameLease>? _collected;

            public PredicateWaiter(FramePredicate match)
            {
                Match = match;
                SingleWaiter = new PendingWaiter();
            }

            public PredicateWaiter(FramePredicate match, FramePredicate isTerminal, int maxFrames)
            {
                Match = match;
                IsTerminal = isTerminal;
                MaxFrames = maxFrames;
                BatchTcs = new TaskCompletionSource<FrameBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
                _collected = new List<FrameLease>(Math.Min(maxFrames, 8));
            }

            public int AddCollectedLocked(FrameLease lease)
            {
                _collected!.Add(lease);
                return _collected.Count;
            }

            public FrameBatch CompleteBatchLocked()
            {
                FrameLease[] items = _collected != null && _collected.Count > 0
                    ? _collected.ToArray()
                    : Array.Empty<FrameLease>();
                _collected?.Clear();
                return new FrameBatch(items);
            }

            public FrameLease[]? DrainCollectedLocked()
            {
                if (_collected == null || _collected.Count == 0) return null;
                FrameLease[] items = _collected.ToArray();
                _collected.Clear();
                return items;
            }
        }

        private readonly IByteTransport _transport;
        private readonly IFrameDecoder _decoder;
        private readonly IFrameEncoder _encoder;
        private readonly FrameKeyExtractor _matcher;
        private readonly SessionOptions _options;
        private readonly Func<long> _clockMs;
        private readonly int _readBufferSize;
        private readonly bool _ownsTransport;
        private readonly SessionMetrics _metrics = new SessionMetrics();
        private readonly BoundedFrameQueue? _unsolicitedQueue;

        private readonly SemaphoreSlim _lifecycleGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _txGate = new SemaphoreSlim(1, 1);
        private readonly object _rxGate = new object();
        private readonly object _dispatchGate = new object();
        private readonly Dictionary<FrameMatchKey, Queue<PendingWaiter>> _waiters = new Dictionary<FrameMatchKey, Queue<PendingWaiter>>();
        private readonly List<PredicateWaiter> _predicateWaiters = new List<PredicateWaiter>();

        private List<(PendingWaiter Waiter, FrameLease Lease)> _pendingMatched = new List<(PendingWaiter, FrameLease)>(4);
        private List<(TaskCompletionSource<FrameBatch> Tcs, FrameBatch? Batch, Exception? Error)>? _pendingBatches;
        private List<FrameLease>? _pendingObservedOnly;
        private List<FrameLease> _pendingAnomalies = new List<FrameLease>(4);
        private List<FrameLease> _pendingUnsolicited = new List<FrameLease>(4);
        private List<Exception>? _pendingCallbackErrors;

        private List<(PendingWaiter Waiter, FrameLease Lease)>? _spareMatched = new List<(PendingWaiter, FrameLease)>(4);
        private List<FrameLease>? _spareAnomalies = new List<FrameLease>(4);
        private List<FrameLease>? _spareUnsolicited = new List<FrameLease>(4);

        private readonly FrameCallback _onFrameCallback;
        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();

        private Task? _rxLoopTask;
        private long _lastTxMs = long.MinValue;
        private long _lastRxChunkMs;
        private int _callbackThreadId;
        private bool _decoderDisposed;
        private bool _started;
        private bool _terminated;
        private Exception? _terminalException;
        private int _disposed;

        /// <summary>
        /// Initializes a new <see cref="ProtocolSession"/> bound to <paramref name="transport"/> and <paramref name="decoder"/>.
        /// </summary>
        public ProtocolSession(
            IByteTransport transport,
            IFrameDecoder decoder,
            IFrameEncoder? encoder = null,
            FrameKeyExtractor? matcher = null,
            SessionOptions? options = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
            _encoder = encoder ?? RawPassThroughEncoder.Instance;
            _matcher = matcher ?? FrameMatchers.SingleFlight();
            _options = options ?? new SessionOptions();

            if (_options.ReadBufferSize < 64)
                throw new ArgumentOutOfRangeException(nameof(options), "ReadBufferSize must be at least 64.");
            if (_options.DefaultTimeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "DefaultTimeoutMs must be positive.");
            if (_options.MinInterCommandDelayMs < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "MinInterCommandDelayMs cannot be negative.");
            if (_options.UnsolicitedQueueCapacity < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "UnsolicitedQueueCapacity cannot be negative.");

            _readBufferSize = _options.ReadBufferSize;
            _ownsTransport = _options.OwnsTransport;
            _clockMs = _options.ClockMs ?? MonotonicClock.GetTimestampMs;
            _unsolicitedQueue = _options.UnsolicitedQueueCapacity > 0
                ? new BoundedFrameQueue(_options.UnsolicitedQueueCapacity)
                : null;
            _onFrameCallback = OnFrameDecoded;

            if (_transport.IsOpen)
            {
                _started = true;
                _lastRxChunkMs = _clockMs();
                _rxLoopTask = Task.Run(RunRxLoopAsync);
            }
        }

        /// <summary>Gets the underlying byte transport.</summary>
        public IByteTransport Transport => _transport;

        /// <summary>Gets the configured frame decoder.</summary>
        public IFrameDecoder Decoder => _decoder;

        /// <summary>Gets the configured frame encoder.</summary>
        public IFrameEncoder Encoder => _encoder;

        /// <summary>Gets the session configuration options.</summary>
        public SessionOptions Options => _options;

        /// <summary>Gets thread-safe runtime traffic and error counters.</summary>
        public SessionMetrics Metrics => _metrics;

        /// <summary>Raised synchronously for every valid decoded frame (both matched replies and unsolicited pushes).</summary>
        public event FrameCallback? FrameReceived;

        /// <summary>Raised synchronously when the decoder emits a malformed, timed-out, or checksum-mismatched frame.</summary>
        public event FrameCallback? AnomalyDetected;

        /// <summary>Raised synchronously when a valid frame does not match any pending waiter.</summary>
        public event FrameCallback? UnsolicitedFrameReceived;

        /// <summary>Raised when the underlying transport closes or faults unexpectedly.</summary>
        public event Action<Exception?>? Disconnected;

        /// <summary>Raised when a user callback or <see cref="FrameKeyExtractor"/> throws an unhandled exception.</summary>
        public event Action<Exception>? CallbackException;

        /// <summary>Opens the transport if needed and starts the background RX loop.</summary>
        public ValueTask StartAsync(CancellationToken cancellationToken = default) =>
            EnsureStartedAsync(cancellationToken);

        /// <summary>Ensures the transport is open and the background RX loop has started.</summary>
        public async ValueTask EnsureStartedAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (_started) return;

            await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                if (_started) return;

                if (!_transport.IsOpen)
                {
                    if (!_options.AutoOpenTransport)
                        throw new InvalidOperationException("Transport is not open and SessionOptions.AutoOpenTransport is false.");
                    await _transport.OpenAsync(cancellationToken).ConfigureAwait(false);
                }

                _started = true;
                _lastRxChunkMs = _clockMs();
                _rxLoopTask = Task.Run(RunRxLoopAsync);
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }

        /// <summary>Encodes <paramref name="payload"/> using <see cref="Encoder"/> and transmits it without awaiting a response.</summary>
        public async ValueTask SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload.Span, txBuf.AsSpan(0, maxLen));
                await _txGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await EnforceSpacingAsync(cancellationToken).ConfigureAwait(false);
                    await WriteWireAsync(txBuf.AsMemory(0, wireLen), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _txGate.Release();
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        /// <summary>Transmits raw pre-encoded <paramref name="wireBytes"/> without awaiting a response.</summary>
        public async ValueTask SendRawAsync(ReadOnlyMemory<byte> wireBytes, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            await _txGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await EnforceSpacingAsync(cancellationToken).ConfigureAwait(false);
                await WriteWireAsync(wireBytes, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _txGate.Release();
            }
        }

        /// <summary>Encodes a custom wire frame into a pooled buffer via <paramref name="encodeFrame"/> and transmits it without awaiting a response.</summary>
        public async ValueTask SendRawAsync<TState>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            CancellationToken cancellationToken = default)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength));
            if (encodeFrame == null) throw new ArgumentNullException(nameof(encodeFrame));

            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            byte[] txBuf = ArrayPool<byte>.Shared.Rent(frameLength);
            try
            {
                EncodeCustomFrame(txBuf, frameLength, state, encodeFrame);

                await _txGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await EnforceSpacingAsync(cancellationToken).ConfigureAwait(false);
                    await WriteWireAsync(txBuf.AsMemory(0, frameLength), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _txGate.Release();
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        /// <summary>Encodes and sends <paramref name="payload"/> and returns the matched response <see cref="FrameLease"/>.</summary>
        public Task<FrameLease> RequestLeaseAsync(
            ReadOnlyMemory<byte> payload,
            FrameMatchKey expectedKey,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            return RequestEncodedLeaseCoreAsync(payload, expectedKey, timeoutMs, cancellationToken);
        }

        /// <summary>Encodes and sends <paramref name="payload"/> and decodes the matched response synchronously via <paramref name="decodeResponse"/>.</summary>
        public async Task<TResponse> RequestAsync<TResponse>(
            ReadOnlyMemory<byte> payload,
            FrameMatchKey expectedKey,
            FrameViewDecoder<TResponse> decodeResponse,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeResponse == null) throw new ArgumentNullException(nameof(decodeResponse));
            using FrameLease lease = await RequestLeaseAsync(payload, expectedKey, timeoutMs, cancellationToken).ConfigureAwait(false);
            return DecodeWithView(lease, decodeResponse);
        }

        /// <summary>Encodes and sends <paramref name="payload"/> and decodes the matched response via <see cref="FrameReader"/>.</summary>
        public async Task<TResponse> RequestAsync<TResponse>(
            ReadOnlyMemory<byte> payload,
            FrameMatchKey expectedKey,
            FrameReaderDecoder<TResponse> decodeReader,
            Endianness endianness = Endianness.Little,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeReader == null) throw new ArgumentNullException(nameof(decodeReader));
            using FrameLease lease = await RequestLeaseAsync(payload, expectedKey, timeoutMs, cancellationToken).ConfigureAwait(false);
            return DecodeWithReader(lease, endianness, decodeReader);
        }

        /// <summary>
        /// Encodes and sends <paramref name="payload"/> and awaits the first valid frame matching <paramref name="match"/>.
        /// Ideal for mixed, text, or asymmetric protocols where a single global <see cref="FrameKeyExtractor"/> does not apply.
        /// </summary>
        public Task<FrameLease> RequestLeaseAsync(
            ReadOnlyMemory<byte> payload,
            FramePredicate match,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            return RequestEncodedPredicateLeaseCoreAsync(payload, match, timeoutMs, cancellationToken);
        }

        /// <summary>
        /// Encodes and sends <paramref name="payload"/> and decodes the first valid frame matching <paramref name="match"/>.
        /// </summary>
        public async Task<TResponse> RequestAsync<TResponse>(
            ReadOnlyMemory<byte> payload,
            FramePredicate match,
            FrameViewDecoder<TResponse> decodeResponse,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeResponse == null) throw new ArgumentNullException(nameof(decodeResponse));
            using FrameLease lease = await RequestLeaseAsync(payload, match, timeoutMs, cancellationToken).ConfigureAwait(false);
            return DecodeWithView(lease, decodeResponse);
        }

        /// <summary>
        /// Encodes and sends <paramref name="payload"/> and decodes the first valid frame matching <paramref name="match"/> via <see cref="FrameReader"/>.
        /// </summary>
        public async Task<TResponse> RequestAsync<TResponse>(
            ReadOnlyMemory<byte> payload,
            FramePredicate match,
            FrameReaderDecoder<TResponse> decodeReader,
            Endianness endianness = Endianness.Little,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeReader == null) throw new ArgumentNullException(nameof(decodeReader));
            using FrameLease lease = await RequestLeaseAsync(payload, match, timeoutMs, cancellationToken).ConfigureAwait(false);
            return DecodeWithReader(lease, endianness, decodeReader);
        }

        /// <summary>
        /// Encodes and sends <paramref name="payload"/> and collects all valid frames matching <paramref name="match"/>
        /// until <paramref name="isTerminal"/> returns <c>true</c> (1-to-N exchanges such as AT multi-line replies,
        /// ACK+Result flows, or paginated dumps).
        /// </summary>
        public Task<FrameBatch> RequestUntilAsync(
            ReadOnlyMemory<byte> payload,
            FramePredicate match,
            FramePredicate isTerminal,
            int maxFrames = 64,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            if (isTerminal == null) throw new ArgumentNullException(nameof(isTerminal));
            if (maxFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrames), "maxFrames must be positive.");
            return RequestEncodedUntilCoreAsync(payload, match, isTerminal, maxFrames, timeoutMs, cancellationToken);
        }

        /// <summary>
        /// Encodes and sends <paramref name="payload"/>, collects matching frames until <paramref name="isTerminal"/> returns <c>true</c>,
        /// projects each frame with <paramref name="decodeItem"/>, and disposes all leased buffers automatically.
        /// </summary>
        public async Task<List<TItem>> RequestUntilAsync<TItem>(
            ReadOnlyMemory<byte> payload,
            FramePredicate match,
            FramePredicate isTerminal,
            FrameViewDecoder<TItem> decodeItem,
            int maxFrames = 64,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeItem == null) throw new ArgumentNullException(nameof(decodeItem));
            using FrameBatch batch = await RequestUntilAsync(payload, match, isTerminal, maxFrames, timeoutMs, cancellationToken).ConfigureAwait(false);
            var list = new List<TItem>(batch.Count);
            for (int i = 0; i < batch.Count; i++)
            {
                list.Add(DecodeWithView(batch[i], decodeItem));
            }
            return list;
        }

        /// <summary>Encodes a custom wire frame and returns the matched response <see cref="FrameLease"/>.</summary>
        public Task<FrameLease> RequestRawLeaseAsync<TState>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            FrameMatchKey expectedKey,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength));
            if (encodeFrame == null) throw new ArgumentNullException(nameof(encodeFrame));
            return RequestRawLeaseCoreAsync(frameLength, state, encodeFrame, expectedKey, timeoutMs, cancellationToken);
        }

        /// <summary>Encodes a custom wire frame and decodes the matched response synchronously via <paramref name="decodeResponse"/>.</summary>
        public async Task<TResponse> RequestRawAsync<TState, TResponse>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            FrameMatchKey expectedKey,
            FrameViewDecoder<TResponse> decodeResponse,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeResponse == null) throw new ArgumentNullException(nameof(decodeResponse));
            using FrameLease lease = await RequestRawLeaseAsync(frameLength, state, encodeFrame, expectedKey, timeoutMs, cancellationToken).ConfigureAwait(false);
            return DecodeWithView(lease, decodeResponse);
        }

        /// <summary>Encodes a custom wire frame and decodes the matched response via <see cref="FrameReader"/>.</summary>
        public async Task<TResponse> RequestRawAsync<TState, TResponse>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            FrameMatchKey expectedKey,
            FrameReaderDecoder<TResponse> decodeReader,
            Endianness endianness = Endianness.Little,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeReader == null) throw new ArgumentNullException(nameof(decodeReader));
            using FrameLease lease = await RequestRawLeaseAsync(frameLength, state, encodeFrame, expectedKey, timeoutMs, cancellationToken).ConfigureAwait(false);
            return DecodeWithReader(lease, endianness, decodeReader);
        }

        /// <summary>Reads the next unsolicited frame from the bounded internal queue.</summary>
        public async ValueTask<FrameLease> ReadUnsolicitedFrameAsync(CancellationToken cancellationToken = default)
        {
            if (_unsolicitedQueue == null)
                throw new InvalidOperationException("Unsolicited queue is disabled because UnsolicitedQueueCapacity is 0.");
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            return await _unsolicitedQueue.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

#if NET8_0_OR_GREATER
        /// <summary>Streams unsolicited frames asynchronously until cancellation, disposal, or transport disconnect.</summary>
        public async IAsyncEnumerable<FrameLease> ReadAllUnsolicitedAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (_unsolicitedQueue == null)
                throw new InvalidOperationException("Unsolicited queue is disabled because UnsolicitedQueueCapacity is 0.");
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            while (!cancellationToken.IsCancellationRequested)
            {
                FrameLease next;
                try
                {
                    next = await _unsolicitedQueue.ReadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested || cancellationToken.IsCancellationRequested)
                {
                    yield break;
                }
                catch (TransportDisconnectedException)
                {
                    yield break;
                }
                catch (ObjectDisposedException)
                {
                    yield break;
                }

                yield return next;
            }
        }
#endif

        /// <summary>Starts a fluent trigger-and-poll transaction using an encoded trigger payload.</summary>
        public TriggerStep Trigger(ReadOnlyMemory<byte> triggerPayload = default) =>
            new TriggerStep(ct => SendAsync(triggerPayload, ct), this);

        /// <summary>Starts a fluent trigger-and-poll transaction using a custom raw trigger frame encoder.</summary>
        public TriggerStep TriggerRaw<TState>(int frameLength, TState state, CustomFrameEncoder<TState> encodeFrame)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength));
            if (encodeFrame == null) throw new ArgumentNullException(nameof(encodeFrame));
            return new TriggerStep(ct => SendRawAsync(frameLength, state, encodeFrame, ct), this);
        }

        /// <summary>Flushes any timed-out partial frame currently held by the decoder.</summary>
        public void FlushStaleRx()
        {
            ThrowIfDisposed();
            lock (_rxGate)
            {
                if (_decoderDisposed) return;
                _decoder.TryFlushTimeout(_clockMs(), _onFrameCallback);
            }
            DispatchPendingReadyFrames();
        }

        private async Task<FrameLease> RequestEncodedLeaseCoreAsync(
            ReadOnlyMemory<byte> payload,
            FrameMatchKey expectedKey,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload.Span, txBuf.AsSpan(0, maxLen));
                return await TransmitWaiterAndAwaitAsync(txBuf.AsMemory(0, wireLen), expectedKey, timeoutMs, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        private async Task<FrameLease> RequestEncodedPredicateLeaseCoreAsync(
            ReadOnlyMemory<byte> payload,
            FramePredicate match,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload.Span, txBuf.AsSpan(0, maxLen));
                return await TransmitPredicateSingleAndAwaitAsync(txBuf.AsMemory(0, wireLen), match, timeoutMs, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        private async Task<FrameBatch> RequestEncodedUntilCoreAsync(
            ReadOnlyMemory<byte> payload,
            FramePredicate match,
            FramePredicate isTerminal,
            int maxFrames,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload.Span, txBuf.AsSpan(0, maxLen));
                return await TransmitPredicateBatchAndAwaitAsync(txBuf.AsMemory(0, wireLen), match, isTerminal, maxFrames, timeoutMs, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        private async Task<FrameLease> TransmitPredicateSingleAndAwaitAsync(
            ReadOnlyMemory<byte> wireData,
            FramePredicate match,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            int effectiveTimeout = timeoutMs ?? _options.DefaultTimeoutMs;
            var waiter = new PredicateWaiter(match);
            bool holdsTxGate = false;

            using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            totalCts.CancelAfter(effectiveTimeout);

            try
            {
                await _txGate.WaitAsync(totalCts.Token).ConfigureAwait(false);
                holdsTxGate = true;

                await EnforceSpacingAsync(totalCts.Token).ConfigureAwait(false);

                EnqueuePredicateWaiter(waiter);
                try
                {
                    await WriteWireAsync(wireData, totalCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    RemovePredicateWaiterAndDisposePartial(waiter);
                    throw;
                }

                if (!_options.HalfDuplex)
                {
                    _txGate.Release();
                    holdsTxGate = false;
                }

                using (totalCts.Token.Register(
                    static state => ((PendingWaiter)state!).Tcs.TrySetCanceled(),
                    waiter.SingleWaiter!))
                {
                    return await waiter.SingleWaiter!.Tcs.Task.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_disposeCts.IsCancellationRequested)
            {
                RemovePredicateWaiterAndDisposePartial(waiter);
                _metrics.IncrementTimeouts();
                if (Volatile.Read(ref _disposed) == 0)
                {
                    FlushStaleRx();
                }
                throw new TimeoutException($"Predicate request timed out after {effectiveTimeout} ms.");
            }
            catch
            {
                RemovePredicateWaiterAndDisposePartial(waiter);
                throw;
            }
            finally
            {
                if (holdsTxGate)
                {
                    _txGate.Release();
                }
            }
        }

        private async Task<FrameBatch> TransmitPredicateBatchAndAwaitAsync(
            ReadOnlyMemory<byte> wireData,
            FramePredicate match,
            FramePredicate isTerminal,
            int maxFrames,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            int effectiveTimeout = timeoutMs ?? _options.DefaultTimeoutMs;
            var waiter = new PredicateWaiter(match, isTerminal, maxFrames);
            bool holdsTxGate = false;

            using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            totalCts.CancelAfter(effectiveTimeout);

            try
            {
                await _txGate.WaitAsync(totalCts.Token).ConfigureAwait(false);
                holdsTxGate = true;

                await EnforceSpacingAsync(totalCts.Token).ConfigureAwait(false);

                EnqueuePredicateWaiter(waiter);
                try
                {
                    await WriteWireAsync(wireData, totalCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    RemovePredicateWaiterAndDisposePartial(waiter);
                    throw;
                }

                if (!_options.HalfDuplex)
                {
                    _txGate.Release();
                    holdsTxGate = false;
                }

                using (totalCts.Token.Register(
                    static state => ((TaskCompletionSource<FrameBatch>)state!).TrySetCanceled(),
                    waiter.BatchTcs!))
                {
                    return await waiter.BatchTcs!.Task.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_disposeCts.IsCancellationRequested)
            {
                RemovePredicateWaiterAndDisposePartial(waiter);
                _metrics.IncrementTimeouts();
                if (Volatile.Read(ref _disposed) == 0)
                {
                    FlushStaleRx();
                }
                throw new TimeoutException($"Multi-frame request timed out after {effectiveTimeout} ms before terminal frame.");
            }
            catch
            {
                RemovePredicateWaiterAndDisposePartial(waiter);
                throw;
            }
            finally
            {
                if (holdsTxGate)
                {
                    _txGate.Release();
                }
            }
        }

        private async Task<FrameLease> RequestRawLeaseCoreAsync<TState>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            FrameMatchKey expectedKey,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);

            byte[] txBuf = ArrayPool<byte>.Shared.Rent(frameLength);
            try
            {
                EncodeCustomFrame(txBuf, frameLength, state, encodeFrame);
                return await TransmitWaiterAndAwaitAsync(txBuf.AsMemory(0, frameLength), expectedKey, timeoutMs, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        private static void EncodeCustomFrame<TState>(
            byte[] txBuf,
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame)
        {
            var span = txBuf.AsSpan(0, frameLength);
            span.Clear();
            encodeFrame(in state, span);
        }

        private static TResponse DecodeWithView<TResponse>(FrameLease lease, FrameViewDecoder<TResponse> decodeResponse)
        {
            var view = lease.AsView();
            return decodeResponse(in view);
        }

        private static TResponse DecodeWithReader<TResponse>(FrameLease lease, Endianness endianness, FrameReaderDecoder<TResponse> decodeReader)
        {
            var reader = lease.CreateReader(endianness);
            return decodeReader(ref reader);
        }

        private async Task<FrameLease> TransmitWaiterAndAwaitAsync(
            ReadOnlyMemory<byte> wireData,
            FrameMatchKey expectedKey,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            int effectiveTimeout = timeoutMs ?? _options.DefaultTimeoutMs;
            var waiter = new PendingWaiter();
            bool holdsTxGate = false;

            using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
            totalCts.CancelAfter(effectiveTimeout);

            try
            {
                await _txGate.WaitAsync(totalCts.Token).ConfigureAwait(false);
                holdsTxGate = true;

                await EnforceSpacingAsync(totalCts.Token).ConfigureAwait(false);

                EnqueueWaiter(expectedKey, waiter);
                try
                {
                    await WriteWireAsync(wireData, totalCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    RemoveWaiter(expectedKey, waiter);
                    throw;
                }

                if (!_options.HalfDuplex)
                {
                    _txGate.Release();
                    holdsTxGate = false;
                }

                using (totalCts.Token.Register(
                    static state => ((PendingWaiter)state!).Tcs.TrySetCanceled(),
                    waiter))
                {
                    return await waiter.Tcs.Task.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_disposeCts.IsCancellationRequested)
            {
                RemoveWaiter(expectedKey, waiter);
                _metrics.IncrementTimeouts();
                if (Volatile.Read(ref _disposed) == 0)
                {
                    FlushStaleRx();
                }
                throw new TimeoutException($"Request for key {expectedKey} timed out after {effectiveTimeout} ms.");
            }
            catch
            {
                RemoveWaiter(expectedKey, waiter);
                throw;
            }
            finally
            {
                if (holdsTxGate)
                {
                    _txGate.Release();
                }
            }
        }

        private async ValueTask EnforceSpacingAsync(CancellationToken cancellationToken)
        {
            int minDelay = _options.MinInterCommandDelayMs;
            if (minDelay > 0 && _lastTxMs != long.MinValue)
            {
                long elapsed = _clockMs() - _lastTxMs;
                if (elapsed < minDelay)
                {
                    await Task.Delay((int)(minDelay - elapsed), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private async ValueTask WriteWireAsync(ReadOnlyMemory<byte> wireData, CancellationToken cancellationToken)
        {
            await _transport.WriteAsync(wireData, cancellationToken).ConfigureAwait(false);
            _lastTxMs = _clockMs();
            _metrics.AddBytesSent(wireData.Length);
        }

        private async Task RunRxLoopAsync()
        {
            byte[] readBuf = ArrayPool<byte>.Shared.Rent(_readBufferSize);
            Task<int>? pendingRead = null;
            Exception? disconnectCause = null;

            try
            {
                while (!_disposeCts.IsCancellationRequested)
                {
                    if (pendingRead == null)
                    {
                        ValueTask<int> vt = _transport.ReadAsync(readBuf, _disposeCts.Token);
                        if (vt.IsCompletedSuccessfully)
                        {
                            int syncBytes = vt.Result;
                            if (syncBytes <= 0) break;
                            ProcessRxChunk(readBuf.AsSpan(0, syncBytes));
                            continue;
                        }
                        pendingRead = vt.AsTask();
                    }

                    int timeoutMs;
                    bool hasPartial;
                    lock (_rxGate)
                    {
                        if (_decoderDisposed) break;
                        timeoutMs = _decoder.SilenceTimeoutMs;
                        hasPartial = _decoder.HasPartialFrame;
                    }

                    if (!hasPartial || timeoutMs <= 0)
                    {
                        int bytesRead = await pendingRead.ConfigureAwait(false);
                        pendingRead = null;
                        if (bytesRead <= 0) break;
                        ProcessRxChunk(readBuf.AsSpan(0, bytesRead));
                    }
                    else
                    {
                        long elapsedSinceRx = Math.Max(0, _clockMs() - Volatile.Read(ref _lastRxChunkMs));
                        int waitMs = Math.Max(1, timeoutMs - (int)Math.Min(elapsedSinceRx, timeoutMs));

                        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                        Task delayTask = Task.Delay(waitMs, delayCts.Token);
                        Task winner = await Task.WhenAny(pendingRead, delayTask).ConfigureAwait(false);

                        if (ReferenceEquals(winner, pendingRead))
                        {
                            delayCts.Cancel();
                            int bytesRead = await pendingRead.ConfigureAwait(false);
                            pendingRead = null;
                            if (bytesRead <= 0) break;
                            ProcessRxChunk(readBuf.AsSpan(0, bytesRead));
                        }
                        else
                        {
                            if (_disposeCts.IsCancellationRequested) break;
                            lock (_rxGate)
                            {
                                if (_decoderDisposed) break;
                                _decoder.TryFlushTimeout(_clockMs(), _onFrameCallback);
                            }
                            DispatchPendingReadyFrames();
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
            {
                // Expected on shutdown.
            }
            catch (Exception ex)
            {
                disconnectCause = ex;
            }
            finally
            {
                if (pendingRead == null || pendingRead.IsCompleted)
                {
                    if (pendingRead != null && pendingRead.IsFaulted)
                    {
                        _ = pendingRead.Exception;
                    }
                    ArrayPool<byte>.Shared.Return(readBuf);
                }
                else
                {
                    // Never return readBuf while an OS/stream ReadAsync still owns it.
                    _ = pendingRead.ContinueWith(
                        static (t, state) =>
                        {
                            if (t.IsFaulted) _ = t.Exception;
                            ArrayPool<byte>.Shared.Return((byte[])state!);
                        },
                        readBuf,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }

                OnTransportTerminated(disconnectCause);
            }
        }

        private void ProcessRxChunk(ReadOnlySpan<byte> chunk)
        {
            _metrics.AddBytesReceived(chunk.Length);
            long now = _clockMs();
            Volatile.Write(ref _lastRxChunkMs, now);

            lock (_rxGate)
            {
                if (_decoderDisposed) return;
                _decoder.Feed(chunk, now, _onFrameCallback);
            }

            DispatchPendingReadyFrames();
        }

        private void OnFrameDecoded(in FrameView frame)
        {
            _metrics.IncrementFramesDecoded();

            if (!frame.IsValid)
            {
                _metrics.IncrementAnomalies();
                if (AnomalyDetected != null)
                {
                    _pendingAnomalies.Add(frame.ToLease());
                }
                return;
            }

            if (_predicateWaiters.Count > 0)
            {
                for (int i = 0; i < _predicateWaiters.Count; i++)
                {
                    PredicateWaiter pw = _predicateWaiters[i];
                    bool hit = false;
                    try
                    {
                        hit = pw.Match(in frame);
                    }
                    catch (Exception ex)
                    {
                        _pendingCallbackErrors ??= new List<Exception>(2);
                        _pendingCallbackErrors.Add(ex);
                    }

                    if (!hit) continue;

                    if (pw.IsTerminal == null)
                    {
                        _predicateWaiters.RemoveAt(i);
                        _pendingMatched.Add((pw.SingleWaiter!, frame.ToLease()));
                        return;
                    }

                    bool terminal = false;
                    try
                    {
                        terminal = pw.IsTerminal(in frame);
                    }
                    catch (Exception ex)
                    {
                        _pendingCallbackErrors ??= new List<Exception>(2);
                        _pendingCallbackErrors.Add(ex);
                    }

                    if (FrameReceived != null)
                    {
                        _pendingObservedOnly ??= new List<FrameLease>(4);
                        _pendingObservedOnly.Add(frame.ToLease());
                    }

                    int count = pw.AddCollectedLocked(frame.ToLease());
                    if (terminal)
                    {
                        _predicateWaiters.RemoveAt(i);
                        FrameBatch batch = pw.CompleteBatchLocked();
                        _pendingBatches ??= new List<(TaskCompletionSource<FrameBatch>, FrameBatch?, Exception?)>(2);
                        _pendingBatches.Add((pw.BatchTcs!, batch, null));
                        return;
                    }

                    if (count >= pw.MaxFrames)
                    {
                        _predicateWaiters.RemoveAt(i);
                        FrameLease[]? overflow = pw.DrainCollectedLocked();
                        if (overflow != null)
                        {
                            for (int k = 0; k < overflow.Length; k++) overflow[k].Dispose();
                        }
                        _pendingBatches ??= new List<(TaskCompletionSource<FrameBatch>, FrameBatch?, Exception?)>(2);
                        _pendingBatches.Add((
                            pw.BatchTcs!,
                            null,
                            new InvalidOperationException($"Multi-frame request exceeded maxFrames ({pw.MaxFrames}) before receiving a terminal frame.")));
                        return;
                    }

                    return;
                }
            }

            bool matched = false;
            FrameMatchKey key = default;
            try
            {
                matched = _matcher(in frame, out key);
            }
            catch (Exception ex)
            {
                _pendingCallbackErrors ??= new List<Exception>(2);
                _pendingCallbackErrors.Add(ex);
            }

            if (matched &&
                _waiters.TryGetValue(key, out Queue<PendingWaiter>? queue) &&
                queue.Count > 0)
            {
                PendingWaiter waiter = queue.Dequeue();
                if (queue.Count == 0)
                {
                    _waiters.Remove(key);
                }
                _pendingMatched.Add((waiter, frame.ToLease()));
                return;
            }

            _metrics.IncrementUnsolicited();
            if (FrameReceived != null || UnsolicitedFrameReceived != null || _unsolicitedQueue != null)
            {
                _pendingUnsolicited.Add(frame.ToLease());
            }
        }

        private void DispatchPendingReadyFrames()
        {
            lock (_dispatchGate)
            {
                DispatchPendingReadyFramesCore();
            }
        }

        private void DispatchPendingReadyFramesCore()
        {
            List<(PendingWaiter Waiter, FrameLease Lease)>? matched = null;
            List<(TaskCompletionSource<FrameBatch> Tcs, FrameBatch? Batch, Exception? Error)>? batches = null;
            List<FrameLease>? observedOnly = null;
            List<FrameLease>? anomalies = null;
            List<FrameLease>? unsolicited = null;
            List<Exception>? errors = null;

            lock (_rxGate)
            {
                if (_pendingMatched.Count > 0)
                {
                    matched = _pendingMatched;
                    _pendingMatched = Interlocked.Exchange(ref _spareMatched, null) ?? new List<(PendingWaiter, FrameLease)>(4);
                }

                if (_pendingBatches != null && _pendingBatches.Count > 0)
                {
                    batches = _pendingBatches;
                    _pendingBatches = null;
                }

                if (_pendingObservedOnly != null && _pendingObservedOnly.Count > 0)
                {
                    observedOnly = _pendingObservedOnly;
                    _pendingObservedOnly = null;
                }

                if (_pendingAnomalies.Count > 0)
                {
                    anomalies = _pendingAnomalies;
                    _pendingAnomalies = Interlocked.Exchange(ref _spareAnomalies, null) ?? new List<FrameLease>(4);
                }

                if (_pendingUnsolicited.Count > 0)
                {
                    unsolicited = _pendingUnsolicited;
                    _pendingUnsolicited = Interlocked.Exchange(ref _spareUnsolicited, null) ?? new List<FrameLease>(4);
                }

                if (_pendingCallbackErrors != null && _pendingCallbackErrors.Count > 0)
                {
                    errors = _pendingCallbackErrors;
                    _pendingCallbackErrors = null;
                }
            }

            if (errors != null)
            {
                for (int i = 0; i < errors.Count; i++)
                {
                    ReportCallbackException(errors[i]);
                }
            }

            var frameReceivedHandler = FrameReceived;

            if (observedOnly != null)
            {
                for (int i = 0; i < observedOnly.Count; i++)
                {
                    using FrameLease lease = observedOnly[i];
                    if (frameReceivedHandler != null)
                    {
                        InvokeFrameCallbackSafely(frameReceivedHandler, lease);
                    }
                }
            }

            if (matched != null)
            {
                try
                {
                    for (int i = 0; i < matched.Count; i++)
                    {
                        var item = matched[i];
                        if (frameReceivedHandler != null)
                        {
                            InvokeFrameCallbackSafely(frameReceivedHandler, item.Lease);
                        }
                        if (!item.Waiter.Tcs.TrySetResult(item.Lease))
                        {
                            item.Lease.Dispose();
                        }
                    }
                }
                finally
                {
                    matched.Clear();
                    Interlocked.CompareExchange(ref _spareMatched, matched, null);
                }
            }

            if (batches != null)
            {
                for (int i = 0; i < batches.Count; i++)
                {
                    var b = batches[i];
                    if (b.Error != null)
                    {
                        b.Tcs.TrySetException(b.Error);
                    }
                    else if (b.Batch != null && !b.Tcs.TrySetResult(b.Batch))
                    {
                        b.Batch.Dispose();
                    }
                }
            }

            if (anomalies != null)
            {
                var anomalyHandler = AnomalyDetected;
                try
                {
                    for (int i = 0; i < anomalies.Count; i++)
                    {
                        using FrameLease lease = anomalies[i];
                        if (anomalyHandler != null)
                        {
                            InvokeFrameCallbackSafely(anomalyHandler, lease);
                        }
                    }
                }
                finally
                {
                    anomalies.Clear();
                    Interlocked.CompareExchange(ref _spareAnomalies, anomalies, null);
                }
            }

            if (unsolicited != null)
            {
                var unsolicitedHandler = UnsolicitedFrameReceived;
                try
                {
                    for (int i = 0; i < unsolicited.Count; i++)
                    {
                        FrameLease lease = unsolicited[i];
                        if (frameReceivedHandler != null)
                        {
                            InvokeFrameCallbackSafely(frameReceivedHandler, lease);
                        }
                        if (unsolicitedHandler != null)
                        {
                            InvokeFrameCallbackSafely(unsolicitedHandler, lease);
                            if (_unsolicitedQueue == null)
                            {
                                lease.Dispose();
                                continue;
                            }
                        }

                        if (_unsolicitedQueue != null)
                        {
                            if (!_unsolicitedQueue.EnqueueOrDropOldest(lease, out bool dropped))
                            {
                                // Queue completed or disposed; EnqueueOrDropOldest disposed the lease.
                            }
                            else if (dropped)
                            {
                                _metrics.IncrementUnsolicitedDropped();
                            }
                        }
                        else
                        {
                            lease.Dispose();
                        }
                    }
                }
                finally
                {
                    unsolicited.Clear();
                    Interlocked.CompareExchange(ref _spareUnsolicited, unsolicited, null);
                }
            }
        }

        private void InvokeFrameCallbackSafely(FrameCallback handler, FrameLease lease)
        {
            int prevThreadId = _callbackThreadId;
            Volatile.Write(ref _callbackThreadId, Environment.CurrentManagedThreadId);
            try
            {
                var view = lease.AsView();
                handler.Invoke(in view);
            }
            catch (Exception ex)
            {
                ReportCallbackException(ex);
            }
            finally
            {
                Volatile.Write(ref _callbackThreadId, prevThreadId);
            }
        }

        private void ReportCallbackException(Exception ex)
        {
            var handler = CallbackException;
            if (handler == null) return;

            int prevThreadId = _callbackThreadId;
            Volatile.Write(ref _callbackThreadId, Environment.CurrentManagedThreadId);
            try
            {
                handler.Invoke(ex);
            }
            catch
            {
                // Isolate exceptions from CallbackException subscribers.
            }
            finally
            {
                Volatile.Write(ref _callbackThreadId, prevThreadId);
            }
        }

        private void EnqueueWaiter(FrameMatchKey key, PendingWaiter waiter)
        {
            lock (_rxGate)
            {
                if (_terminated)
                {
                    throw _terminalException ?? new TransportDisconnectedException("Transport connection closed.");
                }

                if (!_waiters.TryGetValue(key, out Queue<PendingWaiter>? q))
                {
                    q = new Queue<PendingWaiter>();
                    _waiters[key] = q;
                }
                q.Enqueue(waiter);
            }
        }

        private void RemoveWaiter(FrameMatchKey key, PendingWaiter target)
        {
            lock (_rxGate)
            {
                if (!_waiters.TryGetValue(key, out Queue<PendingWaiter>? q) || q.Count == 0)
                    return;

                int n = q.Count;
                for (int i = 0; i < n; i++)
                {
                    var w = q.Dequeue();
                    if (!ReferenceEquals(w, target))
                    {
                        q.Enqueue(w);
                    }
                }

                if (q.Count == 0)
                {
                    _waiters.Remove(key);
                }
            }
        }

        private void EnqueuePredicateWaiter(PredicateWaiter waiter)
        {
            lock (_rxGate)
            {
                if (_terminated)
                {
                    throw _terminalException ?? new TransportDisconnectedException("Transport connection closed.");
                }
                _predicateWaiters.Add(waiter);
            }
        }

        private void RemovePredicateWaiterAndDisposePartial(PredicateWaiter target)
        {
            FrameLease[]? partial;
            lock (_rxGate)
            {
                _predicateWaiters.Remove(target);
                partial = target.DrainCollectedLocked();
            }

            if (partial != null)
            {
                for (int i = 0; i < partial.Length; i++)
                {
                    partial[i].Dispose();
                }
            }
        }

        private void OnTransportTerminated(Exception? cause)
        {
            var err = cause as TransportDisconnectedException
                ?? (cause != null
                    ? new TransportDisconnectedException("Underlying byte transport disconnected.", cause)
                    : new TransportDisconnectedException("Underlying byte transport closed."));

            List<PendingWaiter> allWaiters;
            List<PredicateWaiter>? allPredicateWaiters = null;
            List<FrameLease>? partialLeases = null;
            bool fireEvent = false;
            lock (_rxGate)
            {
                if (_terminated) return;
                _terminated = true;
                _terminalException = err;
                fireEvent = Volatile.Read(ref _disposed) == 0;

                allWaiters = new List<PendingWaiter>();
                foreach (var q in _waiters.Values)
                {
                    while (q.Count > 0) allWaiters.Add(q.Dequeue());
                }
                _waiters.Clear();

                if (_predicateWaiters.Count > 0)
                {
                    allPredicateWaiters = new List<PredicateWaiter>(_predicateWaiters);
                    _predicateWaiters.Clear();
                    for (int i = 0; i < allPredicateWaiters.Count; i++)
                    {
                        FrameLease[]? drained = allPredicateWaiters[i].DrainCollectedLocked();
                        if (drained != null)
                        {
                            partialLeases ??= new List<FrameLease>(drained.Length);
                            partialLeases.AddRange(drained);
                        }
                    }
                }
            }

            if (partialLeases != null)
            {
                for (int i = 0; i < partialLeases.Count; i++)
                {
                    partialLeases[i].Dispose();
                }
            }

            for (int i = 0; i < allWaiters.Count; i++)
            {
                allWaiters[i].Tcs.TrySetException(err);
            }

            if (allPredicateWaiters != null)
            {
                for (int i = 0; i < allPredicateWaiters.Count; i++)
                {
                    PredicateWaiter pw = allPredicateWaiters[i];
                    pw.SingleWaiter?.Tcs.TrySetException(err);
                    pw.BatchTcs?.TrySetException(err);
                }
            }

            _unsolicitedQueue?.Complete(err);

            if (fireEvent)
            {
                var handler = Disconnected;
                if (handler != null)
                {
                    int prevThreadId = _callbackThreadId;
                    Volatile.Write(ref _callbackThreadId, Environment.CurrentManagedThreadId);
                    try
                    {
                        handler.Invoke(cause);
                    }
                    catch (Exception ex)
                    {
                        ReportCallbackException(ex);
                    }
                    finally
                    {
                        Volatile.Write(ref _callbackThreadId, prevThreadId);
                    }
                }
            }
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(ProtocolSession));
        }

        /// <summary>Stops the session, terminates pending waiters, and releases owned resources.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _disposeCts.Cancel();
            if (_ownsTransport)
            {
                _transport.Dispose();
            }

            OnTransportTerminated(new ObjectDisposedException(nameof(ProtocolSession)));

            if (Volatile.Read(ref _callbackThreadId) != Environment.CurrentManagedThreadId)
            {
                try
                {
                    _rxLoopTask?.Wait(TimeSpan.FromSeconds(2));
                }
                catch
                {
                    // Ignore shutdown exceptions during Dispose.
                }
            }

            lock (_rxGate)
            {
                if (!_decoderDisposed)
                {
                    _decoderDisposed = true;
                    _decoder.Dispose();
                }
            }

            _unsolicitedQueue?.Dispose();
            if (_rxLoopTask == null || _rxLoopTask.IsCompleted)
            {
                _disposeCts.Dispose();
            }
        }

#if NET8_0_OR_GREATER
        /// <summary>Asynchronously stops the session, closes any owned transport, and releases owned resources.</summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _disposeCts.Cancel();
            if (_ownsTransport)
            {
                await _transport.CloseAsync().ConfigureAwait(false);
                await _transport.DisposeAsync().ConfigureAwait(false);
            }

            OnTransportTerminated(new ObjectDisposedException(nameof(ProtocolSession)));

            if (_rxLoopTask != null && Volatile.Read(ref _callbackThreadId) != Environment.CurrentManagedThreadId)
            {
                try
                {
                    await _rxLoopTask.ConfigureAwait(false);
                }
                catch
                {
                    // Ignore shutdown exceptions during DisposeAsync.
                }
            }

            lock (_rxGate)
            {
                if (!_decoderDisposed)
                {
                    _decoderDisposed = true;
                    _decoder.Dispose();
                }
            }

            _unsolicitedQueue?.Dispose();
            if (_rxLoopTask == null || _rxLoopTask.IsCompleted)
            {
                _disposeCts.Dispose();
            }
        }
#endif
    }
}
