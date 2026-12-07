using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Compat;
using SerialForge.Core.Framing;
using SerialForge.Core.Time;
using SerialForge.Core.Transport;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Dedicated-thread, full/half-duplex protocol session engine for <c>net40</c> (Windows XP / legacy .NET Framework).
    /// Provides both first-class synchronous blocking APIs (requiring zero <c>Microsoft.Bcl.Async</c> dependency)
    /// and native <see cref="Task{TResult}"/> overloads backed by pure .NET 4.0 <see cref="TaskCompletionSource{TResult}"/>.
    /// </summary>
    public sealed class ProtocolSession : IDisposable
    {
        private sealed class PendingWaiter : IDisposable
        {
            private readonly object _gate = new object();
            private readonly ManualResetEventSlim? _syncSignal;
            private readonly TaskCompletionSource<FrameLease>? _asyncTcs;
            private bool _completed;
            private FrameLease? _result;
            private Exception? _exception;
            private bool _canceled;

            public PendingWaiter(bool isAsync)
            {
                if (isAsync)
                {
                    _asyncTcs = new TaskCompletionSource<FrameLease>();
                }
                else
                {
                    _syncSignal = new ManualResetEventSlim(false);
                }
            }

            public Task<FrameLease> Task => _asyncTcs!.Task;

            public bool TrySetResult(FrameLease lease)
            {
                lock (_gate)
                {
                    if (_completed) return false;
                    _completed = true;
                    _result = lease;
                }

                if (_syncSignal != null)
                {
                    SafeSet(_syncSignal);
                }
                else if (_asyncTcs != null)
                {
                    // Dispatch asynchronously on net40 so Task continuations never hijack the RX thread.
                    ThreadPool.QueueUserWorkItem(static state =>
                    {
                        var pair = (AsyncResultDispatch)state!;
                        if (!pair.Tcs.TrySetResult(pair.Lease))
                        {
                            pair.Lease.Dispose();
                        }
                    }, new AsyncResultDispatch(_asyncTcs, lease));
                }

                return true;
            }

            public bool TrySetException(Exception ex)
            {
                lock (_gate)
                {
                    if (_completed) return false;
                    _completed = true;
                    _exception = ex;
                }

                if (_syncSignal != null)
                {
                    SafeSet(_syncSignal);
                }
                else if (_asyncTcs != null)
                {
                    ThreadPool.QueueUserWorkItem(static state =>
                    {
                        var pair = (AsyncErrorDispatch)state!;
                        pair.Tcs.TrySetException(pair.Error);
                    }, new AsyncErrorDispatch(_asyncTcs, ex));
                }

                return true;
            }

            public bool TrySetCanceled()
            {
                lock (_gate)
                {
                    if (_completed) return false;
                    _completed = true;
                    _canceled = true;
                }

                if (_syncSignal != null)
                {
                    SafeSet(_syncSignal);
                }
                else if (_asyncTcs != null)
                {
                    ThreadPool.QueueUserWorkItem(static state =>
                    {
                        ((TaskCompletionSource<FrameLease>)state!).TrySetCanceled();
                    }, _asyncTcs);
                }

                return true;
            }

            public FrameLease WaitSync(int remainingMs, CancellationToken cancellationToken, FrameMatchKey key, int totalTimeoutMs)
            {
                if (remainingMs <= 0)
                    throw new TimeoutException($"Request for key {key} timed out after {totalTimeoutMs} ms.");

                bool signaled;
                try
                {
                    signaled = _syncSignal!.Wait(remainingMs, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    TryCancelAndDisposeLateResult();
                    throw;
                }

                if (!signaled)
                {
                    if (!TryCancelAndDisposeLateResult())
                    {
                        // Completed right at the deadline; deliver the result instead of throwing.
                        return ExtractResultOrThrow(key, totalTimeoutMs);
                    }
                    throw new TimeoutException($"Request for key {key} timed out after {totalTimeoutMs} ms.");
                }

                return ExtractResultOrThrow(key, totalTimeoutMs);
            }

            private bool TryCancelAndDisposeLateResult()
            {
                lock (_gate)
                {
                    if (_completed) return false;
                    _completed = true;
                    _canceled = true;
                    return true;
                }
            }

            private FrameLease ExtractResultOrThrow(FrameMatchKey key, int totalTimeoutMs)
            {
                lock (_gate)
                {
                    if (_result != null) return _result;
                    if (_exception != null) throw _exception;
                    if (_canceled) throw new OperationCanceledException();
                    throw new TimeoutException($"Request for key {key} timed out after {totalTimeoutMs} ms.");
                }
            }

            public void Dispose()
            {
                try
                {
                    _syncSignal?.Dispose();
                }
                catch
                {
                    // Ignore dispose races.
                }
            }

            private static void SafeSet(ManualResetEventSlim evt)
            {
                try
                {
                    evt.Set();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private sealed class AsyncResultDispatch
        {
            public readonly TaskCompletionSource<FrameLease> Tcs;
            public readonly FrameLease Lease;

            public AsyncResultDispatch(TaskCompletionSource<FrameLease> tcs, FrameLease lease)
            {
                Tcs = tcs;
                Lease = lease;
            }
        }

        private sealed class AsyncErrorDispatch
        {
            public readonly TaskCompletionSource<FrameLease> Tcs;
            public readonly Exception Error;

            public AsyncErrorDispatch(TaskCompletionSource<FrameLease> tcs, Exception error)
            {
                Tcs = tcs;
                Error = error;
            }
        }

        private sealed class BatchWaiter : IDisposable
        {
            private readonly object _gate = new object();
            private readonly ManualResetEventSlim _signal = new ManualResetEventSlim(false);
            private bool _completed;
            private FrameBatch? _result;
            private Exception? _exception;
            private bool _canceled;

            public bool TrySetResult(FrameBatch batch)
            {
                lock (_gate)
                {
                    if (_completed) return false;
                    _completed = true;
                    _result = batch;
                }
                SafeSet(_signal);
                return true;
            }

            public bool TrySetException(Exception ex)
            {
                lock (_gate)
                {
                    if (_completed) return false;
                    _completed = true;
                    _exception = ex;
                }
                SafeSet(_signal);
                return true;
            }

            public FrameBatch WaitSync(int remainingMs, CancellationToken cancellationToken, int totalTimeoutMs)
            {
                if (remainingMs <= 0)
                    throw new TimeoutException($"Multi-frame request timed out after {totalTimeoutMs} ms before terminal frame.");

                bool signaled;
                try
                {
                    signaled = _signal.Wait(remainingMs, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    TryCancelAndDisposeLateResult();
                    throw;
                }

                if (!signaled)
                {
                    if (!TryCancelAndDisposeLateResult())
                    {
                        return ExtractResultOrThrow(totalTimeoutMs);
                    }
                    throw new TimeoutException($"Multi-frame request timed out after {totalTimeoutMs} ms before terminal frame.");
                }

                return ExtractResultOrThrow(totalTimeoutMs);
            }

            private bool TryCancelAndDisposeLateResult()
            {
                lock (_gate)
                {
                    if (_completed) return false;
                    _completed = true;
                    _canceled = true;
                    return true;
                }
            }

            private FrameBatch ExtractResultOrThrow(int totalTimeoutMs)
            {
                lock (_gate)
                {
                    if (_result != null) return _result;
                    if (_exception != null) throw _exception;
                    if (_canceled) throw new OperationCanceledException();
                    throw new TimeoutException($"Multi-frame request timed out after {totalTimeoutMs} ms before terminal frame.");
                }
            }

            public void Dispose()
            {
                try { _signal.Dispose(); } catch { }
            }

            private static void SafeSet(ManualResetEventSlim evt)
            {
                try { evt.Set(); } catch (ObjectDisposedException) { }
            }
        }

        private sealed class PredicateWaiter : IDisposable
        {
            public FramePredicate Match { get; }
            public FramePredicate? IsTerminal { get; }
            public int MaxFrames { get; }
            public PendingWaiter? SingleWaiter { get; }
            public BatchWaiter? MultiWaiter { get; }
            private List<FrameLease>? _collected;

            public PredicateWaiter(FramePredicate match, bool isAsync)
            {
                Match = match;
                SingleWaiter = new PendingWaiter(isAsync);
            }

            public PredicateWaiter(FramePredicate match, FramePredicate isTerminal, int maxFrames)
            {
                Match = match;
                IsTerminal = isTerminal;
                MaxFrames = maxFrames;
                MultiWaiter = new BatchWaiter();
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
                    : new FrameLease[0];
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

            public void Dispose()
            {
                SingleWaiter?.Dispose();
                MultiWaiter?.Dispose();
            }
        }

        private readonly struct BatchDispatchItem
        {
            public readonly BatchWaiter Waiter;
            public readonly FrameBatch? Batch;
            public readonly Exception? Error;

            public BatchDispatchItem(BatchWaiter waiter, FrameBatch? batch, Exception? error)
            {
                Waiter = waiter;
                Batch = batch;
                Error = error;
            }
        }

        private readonly struct MatchedItem
        {
            public readonly PendingWaiter Waiter;
            public readonly FrameLease Lease;

            public MatchedItem(PendingWaiter waiter, FrameLease lease)
            {
                Waiter = waiter;
                Lease = lease;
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

        private readonly object _lifecycleGate = new object();
        private readonly SemaphoreSlim _txGate = new SemaphoreSlim(1, 1);
        private readonly object _rxGate = new object();
        private readonly object _dispatchGate = new object();
        private readonly Dictionary<FrameMatchKey, Queue<PendingWaiter>> _waiters = new Dictionary<FrameMatchKey, Queue<PendingWaiter>>();
        private readonly List<PredicateWaiter> _predicateWaiters = new List<PredicateWaiter>();

        private List<MatchedItem> _pendingMatched = new List<MatchedItem>(4);
        private List<BatchDispatchItem>? _pendingBatches;
        private List<FrameLease>? _pendingObservedOnly;
        private List<FrameLease> _pendingAnomalies = new List<FrameLease>(4);
        private List<FrameLease> _pendingUnsolicited = new List<FrameLease>(4);
        private List<Exception>? _pendingCallbackErrors;

        private List<MatchedItem>? _spareMatched = new List<MatchedItem>(4);
        private List<FrameLease>? _spareAnomalies = new List<FrameLease>(4);
        private List<FrameLease>? _spareUnsolicited = new List<FrameLease>(4);

        private readonly FrameCallback _onFrameCallback;
        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();

        private Thread? _rxThread;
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
                StartRxThreadLocked();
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

        /// <summary>Opens the transport if needed and starts the background RX thread.</summary>
        public void Start() => EnsureStarted();

        /// <summary>Ensures the transport is open and the background RX thread has started.</summary>
        public void EnsureStarted()
        {
            ThrowIfDisposed();
            if (_started) return;

            lock (_lifecycleGate)
            {
                ThrowIfDisposed();
                if (_started) return;

                if (!_transport.IsOpen)
                {
                    if (!_options.AutoOpenTransport)
                        throw new InvalidOperationException("Transport is not open and SessionOptions.AutoOpenTransport is false.");
                    _transport.Open();
                }

                StartRxThreadLocked();
            }
        }

        /// <summary>Encodes <paramref name="payload"/> using <see cref="Encoder"/> and transmits it without awaiting a response.</summary>
        public void Send(ReadOnlyByteSlice payload, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureStarted();

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload, txBuf.AsSpan(0, maxLen));
                AcquireTxGate(Timeout.Infinite, cancellationToken);
                try
                {
                    EnforceSpacingSync(long.MaxValue, cancellationToken);
                    WriteWire(txBuf, 0, wireLen);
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
        public void SendRaw(ReadOnlyByteSlice wireBytes, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureStarted();

            byte[]? rented = null;
            byte[] src;
            int offset;
            if (wireBytes.RawArray != null)
            {
                src = wireBytes.RawArray;
                offset = wireBytes.RawOffset;
            }
            else
            {
                rented = ArrayPool<byte>.Shared.Rent(wireBytes.Length);
                wireBytes.CopyTo(rented.AsSpan(0, wireBytes.Length));
                src = rented;
                offset = 0;
            }

            try
            {
                AcquireTxGate(Timeout.Infinite, cancellationToken);
                try
                {
                    EnforceSpacingSync(long.MaxValue, cancellationToken);
                    WriteWire(src, offset, wireBytes.Length);
                }
                finally
                {
                    _txGate.Release();
                }
            }
            finally
            {
                if (rented != null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }

        /// <summary>Encodes a custom wire frame into a pooled buffer via <paramref name="encodeFrame"/> and transmits it.</summary>
        public void SendRaw<TState>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            CancellationToken cancellationToken = default)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength));
            if (encodeFrame == null) throw new ArgumentNullException(nameof(encodeFrame));

            ThrowIfDisposed();
            EnsureStarted();

            byte[] txBuf = ArrayPool<byte>.Shared.Rent(frameLength);
            try
            {
                EncodeCustomFrame(txBuf, frameLength, state, encodeFrame);
                AcquireTxGate(Timeout.Infinite, cancellationToken);
                try
                {
                    EnforceSpacingSync(long.MaxValue, cancellationToken);
                    WriteWire(txBuf, 0, frameLength);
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

        /// <summary>Synchronously encodes and sends <paramref name="payload"/> and blocks until the matched <see cref="FrameLease"/> arrives.</summary>
        public FrameLease RequestLease(
            ReadOnlyByteSlice payload,
            FrameMatchKey expectedKey,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureStarted();

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload, txBuf.AsSpan(0, maxLen));
                return TransmitWaiterAndWaitSync(txBuf, 0, wireLen, expectedKey, timeoutMs, cancellationToken);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        /// <summary>Synchronously sends <paramref name="payload"/> and decodes the matched response using <paramref name="decodeResponse"/>.</summary>
        public TResponse Request<TResponse>(
            ReadOnlyByteSlice payload,
            FrameMatchKey expectedKey,
            FrameViewDecoder<TResponse> decodeResponse,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeResponse == null) throw new ArgumentNullException(nameof(decodeResponse));
            using var lease = RequestLease(payload, expectedKey, timeoutMs, cancellationToken);
            var view = lease.AsView();
            return decodeResponse(in view);
        }

        /// <summary>Synchronously sends <paramref name="payload"/> and decodes the matched response via a sequential <see cref="FrameReader"/>.</summary>
        public TResponse Request<TResponse>(
            ReadOnlyByteSlice payload,
            FrameMatchKey expectedKey,
            FrameReaderDecoder<TResponse> decodeReader,
            Endianness endianness = Endianness.Little,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeReader == null) throw new ArgumentNullException(nameof(decodeReader));
            using var lease = RequestLease(payload, expectedKey, timeoutMs, cancellationToken);
            var reader = lease.CreateReader(endianness);
            return decodeReader(ref reader);
        }

        /// <summary>
        /// Synchronously encodes and sends <paramref name="payload"/> and blocks until the first valid frame matching <paramref name="match"/> arrives.
        /// </summary>
        public FrameLease RequestLease(
            ReadOnlyByteSlice payload,
            FramePredicate match,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            ThrowIfDisposed();
            EnsureStarted();

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload, txBuf.AsSpan(0, maxLen));
                return TransmitPredicateSingleAndWaitSync(txBuf, 0, wireLen, match, timeoutMs, cancellationToken);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        /// <summary>Synchronously sends <paramref name="payload"/> and decodes the first valid frame matching <paramref name="match"/>.</summary>
        public TResponse Request<TResponse>(
            ReadOnlyByteSlice payload,
            FramePredicate match,
            FrameViewDecoder<TResponse> decodeResponse,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeResponse == null) throw new ArgumentNullException(nameof(decodeResponse));
            using var lease = RequestLease(payload, match, timeoutMs, cancellationToken);
            var view = lease.AsView();
            return decodeResponse(in view);
        }

        /// <summary>Synchronously sends <paramref name="payload"/> and decodes the first valid frame matching <paramref name="match"/> via <see cref="FrameReader"/>.</summary>
        public TResponse Request<TResponse>(
            ReadOnlyByteSlice payload,
            FramePredicate match,
            FrameReaderDecoder<TResponse> decodeReader,
            Endianness endianness = Endianness.Little,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeReader == null) throw new ArgumentNullException(nameof(decodeReader));
            using var lease = RequestLease(payload, match, timeoutMs, cancellationToken);
            var reader = lease.CreateReader(endianness);
            return decodeReader(ref reader);
        }

        /// <summary>
        /// Synchronously encodes and sends <paramref name="payload"/> and collects all valid frames matching <paramref name="match"/>
        /// until <paramref name="isTerminal"/> returns <c>true</c> (1-to-N exchanges such as AT multi-line replies or paginated dumps).
        /// </summary>
        public FrameBatch RequestUntil(
            ReadOnlyByteSlice payload,
            FramePredicate match,
            FramePredicate isTerminal,
            int maxFrames = 64,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (match == null) throw new ArgumentNullException(nameof(match));
            if (isTerminal == null) throw new ArgumentNullException(nameof(isTerminal));
            if (maxFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maxFrames), "maxFrames must be positive.");

            ThrowIfDisposed();
            EnsureStarted();

            int maxLen = _encoder.GetMaxEncodedLength(payload.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payload, txBuf.AsSpan(0, maxLen));
                return TransmitPredicateBatchAndWaitSync(txBuf, 0, wireLen, match, isTerminal, maxFrames, timeoutMs, cancellationToken);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        /// <summary>
        /// Synchronously sends <paramref name="payload"/>, collects matching frames until <paramref name="isTerminal"/> returns <c>true</c>,
        /// projects each frame with <paramref name="decodeItem"/>, and disposes all leased buffers automatically.
        /// </summary>
        public List<TItem> RequestUntil<TItem>(
            ReadOnlyByteSlice payload,
            FramePredicate match,
            FramePredicate isTerminal,
            FrameViewDecoder<TItem> decodeItem,
            int maxFrames = 64,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeItem == null) throw new ArgumentNullException(nameof(decodeItem));
            using var batch = RequestUntil(payload, match, isTerminal, maxFrames, timeoutMs, cancellationToken);
            var list = new List<TItem>(batch.Count);
            for (int i = 0; i < batch.Count; i++)
            {
                var view = batch[i].AsView();
                list.Add(decodeItem(in view));
            }
            return list;
        }

        /// <summary>Synchronously transmits a custom raw frame and blocks until the matched <see cref="FrameLease"/> arrives.</summary>
        public FrameLease RequestRawLease<TState>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            FrameMatchKey expectedKey,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength));
            if (encodeFrame == null) throw new ArgumentNullException(nameof(encodeFrame));

            ThrowIfDisposed();
            EnsureStarted();

            byte[] txBuf = ArrayPool<byte>.Shared.Rent(frameLength);
            try
            {
                EncodeCustomFrame(txBuf, frameLength, state, encodeFrame);
                return TransmitWaiterAndWaitSync(txBuf, 0, frameLength, expectedKey, timeoutMs, cancellationToken);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }
        }

        /// <summary>Synchronously transmits a custom raw frame and decodes the matched response using <paramref name="decodeResponse"/>.</summary>
        public TResponse RequestRaw<TState, TResponse>(
            int frameLength,
            TState state,
            CustomFrameEncoder<TState> encodeFrame,
            FrameMatchKey expectedKey,
            FrameViewDecoder<TResponse> decodeResponse,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeResponse == null) throw new ArgumentNullException(nameof(decodeResponse));
            using var lease = RequestRawLease(frameLength, state, encodeFrame, expectedKey, timeoutMs, cancellationToken);
            var view = lease.AsView();
            return decodeResponse(in view);
        }

        /// <summary>Synchronously transmits a custom raw frame and decodes the matched response via a sequential <see cref="FrameReader"/>.</summary>
        public TResponse RequestRaw<TState, TResponse>(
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
            using var lease = RequestRawLease(frameLength, state, encodeFrame, expectedKey, timeoutMs, cancellationToken);
            var reader = lease.CreateReader(endianness);
            return decodeReader(ref reader);
        }

        /// <summary>
        /// Asynchronously sends <paramref name="payload"/> and returns a .NET 4.0 <see cref="Task{TResult}"/>
        /// that completes with the matched <see cref="FrameLease"/> (requires zero <c>Microsoft.Bcl.Async</c>).
        /// </summary>
        public Task<FrameLease> RequestLeaseAsync(
            ReadOnlyByteSlice payload,
            FrameMatchKey expectedKey,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureStarted();

            byte[] payloadCopy = payload.ToArray();
            int effectiveTimeout = timeoutMs ?? _options.DefaultTimeoutMs;

            if (_options.HalfDuplex)
            {
                return Task.Factory.StartNew(
                    () => RequestLease(payloadCopy, expectedKey, effectiveTimeout, cancellationToken),
                    cancellationToken,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            }

            return RequestLeaseAsyncFullDuplex(payloadCopy, expectedKey, effectiveTimeout, cancellationToken);
        }

        /// <summary>Asynchronously sends <paramref name="payload"/> and decodes the matched response using <paramref name="decodeResponse"/>.</summary>
        public Task<TResponse> RequestAsync<TResponse>(
            ReadOnlyByteSlice payload,
            FrameMatchKey expectedKey,
            FrameViewDecoder<TResponse> decodeResponse,
            int? timeoutMs = null,
            CancellationToken cancellationToken = default)
        {
            if (decodeResponse == null) throw new ArgumentNullException(nameof(decodeResponse));
            return RequestLeaseAsync(payload, expectedKey, timeoutMs, cancellationToken).ContinueWith(
                t =>
                {
                    using var lease = t.Result;
                    var view = lease.AsView();
                    return decodeResponse(in view);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>
        /// Attempts to dequeue the next unsolicited <see cref="FrameLease"/> from the bounded queue within <paramref name="timeoutMs"/>.
        /// </summary>
        public bool TryReadUnsolicited(out FrameLease? lease, int timeoutMs = Timeout.Infinite, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (_unsolicitedQueue == null)
                throw new InvalidOperationException("UnsolicitedFrameQueue is disabled (SessionOptions.UnsolicitedQueueCapacity == 0).");
            EnsureStarted();
            return _unsolicitedQueue.TryDequeue(out lease, timeoutMs, cancellationToken);
        }

        /// <summary>Starts a fluent trigger-and-poll transaction using an encoded trigger payload.</summary>
        public TriggerStep Trigger(ReadOnlyByteSlice triggerPayload)
        {
            byte[] copy = triggerPayload.ToArray();
            return new TriggerStep(ct => Send(copy, ct), this);
        }

        /// <summary>Starts a fluent trigger-and-poll transaction using a custom raw trigger frame encoder.</summary>
        public TriggerStep TriggerRaw<TState>(int frameLength, TState state, CustomFrameEncoder<TState> encodeFrame)
        {
            if (frameLength <= 0) throw new ArgumentOutOfRangeException(nameof(frameLength));
            if (encodeFrame == null) throw new ArgumentNullException(nameof(encodeFrame));
            return new TriggerStep(ct => SendRaw(frameLength, state, encodeFrame, ct), this);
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

        private Task<FrameLease> RequestLeaseAsyncFullDuplex(
            byte[] payloadCopy,
            FrameMatchKey expectedKey,
            int effectiveTimeout,
            CancellationToken cancellationToken)
        {
            var waiter = new PendingWaiter(isAsync: true);
            long deadlineMs = _clockMs() + effectiveTimeout;

            int maxLen = _encoder.GetMaxEncodedLength(payloadCopy.Length);
            byte[] txBuf = ArrayPool<byte>.Shared.Rent(maxLen);
            try
            {
                int wireLen = _encoder.Encode(payloadCopy, txBuf.AsSpan(0, maxLen));
                int remaining = (int)Math.Max(1, deadlineMs - _clockMs());
                AcquireTxGate(remaining, cancellationToken);
                try
                {
                    EnforceSpacingSync(deadlineMs, cancellationToken);
                    EnqueueWaiter(expectedKey, waiter);
                    try
                    {
                        WriteWire(txBuf, 0, wireLen);
                    }
                    catch
                    {
                        RemoveWaiter(expectedKey, waiter);
                        throw;
                    }
                }
                finally
                {
                    _txGate.Release();
                }
            }
            catch (Exception ex)
            {
                var failed = new TaskCompletionSource<FrameLease>();
                if (ex is OperationCanceledException)
                    failed.TrySetCanceled();
                else
                    failed.TrySetException(ex);
                return failed.Task;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(txBuf);
            }

            int waitBudget = (int)Math.Max(1, deadlineMs - _clockMs());
            CancellationTokenRegistration cancelReg = default;
            if (cancellationToken.CanBeCanceled)
            {
                cancelReg = cancellationToken.Register(() =>
                {
                    RemoveWaiter(expectedKey, waiter);
                    waiter.TrySetCanceled();
                });
            }

            Timer? timeoutTimer = null;
            timeoutTimer = new Timer(_ =>
            {
                RemoveWaiter(expectedKey, waiter);
                if (waiter.TrySetException(new TimeoutException($"Request for key {expectedKey} timed out after {effectiveTimeout} ms.")))
                {
                    _metrics.IncrementTimeouts();
                    if (VolatileCompat.Read(ref _disposed) == 0)
                    {
                        try { FlushStaleRx(); } catch { }
                    }
                }
            }, null, waitBudget, Timeout.Infinite);

            waiter.Task.ContinueWith(_ =>
            {
                cancelReg.Dispose();
                try { timeoutTimer.Dispose(); } catch { }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            return waiter.Task;
        }

        private FrameLease TransmitWaiterAndWaitSync(
            byte[] wireBuffer,
            int offset,
            int count,
            FrameMatchKey expectedKey,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            int effectiveTimeout = timeoutMs ?? _options.DefaultTimeoutMs;
            long deadlineMs = _clockMs() + effectiveTimeout;
            using var waiter = new PendingWaiter(isAsync: false);
            bool holdsTxGate = false;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);

            try
            {
                int gateBudget = (int)Math.Max(0, deadlineMs - _clockMs());
                if (gateBudget == 0 || !TryAcquireTxGate(gateBudget, linkedCts.Token))
                {
                    throw new TimeoutException($"Request for key {expectedKey} timed out after {effectiveTimeout} ms.");
                }
                holdsTxGate = true;

                EnforceSpacingSync(deadlineMs, linkedCts.Token);

                EnqueueWaiter(expectedKey, waiter);
                try
                {
                    WriteWire(wireBuffer, offset, count);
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

                int remaining = (int)(deadlineMs - _clockMs());
                return waiter.WaitSync(remaining, linkedCts.Token, expectedKey, effectiveTimeout);
            }
            catch (TimeoutException)
            {
                RemoveWaiter(expectedKey, waiter);
                _metrics.IncrementTimeouts();
                if (VolatileCompat.Read(ref _disposed) == 0)
                {
                    FlushStaleRx();
                }
                throw;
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

        private FrameLease TransmitPredicateSingleAndWaitSync(
            byte[] wireBuffer,
            int offset,
            int count,
            FramePredicate match,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            int effectiveTimeout = timeoutMs ?? _options.DefaultTimeoutMs;
            long deadlineMs = _clockMs() + effectiveTimeout;
            using var waiter = new PredicateWaiter(match, isAsync: false);
            bool holdsTxGate = false;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);

            try
            {
                int gateBudget = (int)Math.Max(0, deadlineMs - _clockMs());
                if (gateBudget == 0 || !TryAcquireTxGate(gateBudget, linkedCts.Token))
                {
                    throw new TimeoutException($"Predicate request timed out after {effectiveTimeout} ms.");
                }
                holdsTxGate = true;

                EnforceSpacingSync(deadlineMs, linkedCts.Token);

                EnqueuePredicateWaiter(waiter);
                try
                {
                    WriteWire(wireBuffer, offset, count);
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

                int remaining = (int)(deadlineMs - _clockMs());
                return waiter.SingleWaiter!.WaitSync(remaining, linkedCts.Token, default, effectiveTimeout);
            }
            catch (TimeoutException)
            {
                RemovePredicateWaiterAndDisposePartial(waiter);
                _metrics.IncrementTimeouts();
                if (VolatileCompat.Read(ref _disposed) == 0)
                {
                    FlushStaleRx();
                }
                throw;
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

        private FrameBatch TransmitPredicateBatchAndWaitSync(
            byte[] wireBuffer,
            int offset,
            int count,
            FramePredicate match,
            FramePredicate isTerminal,
            int maxFrames,
            int? timeoutMs,
            CancellationToken cancellationToken)
        {
            int effectiveTimeout = timeoutMs ?? _options.DefaultTimeoutMs;
            long deadlineMs = _clockMs() + effectiveTimeout;
            using var waiter = new PredicateWaiter(match, isTerminal, maxFrames);
            bool holdsTxGate = false;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);

            try
            {
                int gateBudget = (int)Math.Max(0, deadlineMs - _clockMs());
                if (gateBudget == 0 || !TryAcquireTxGate(gateBudget, linkedCts.Token))
                {
                    throw new TimeoutException($"Multi-frame request timed out after {effectiveTimeout} ms before terminal frame.");
                }
                holdsTxGate = true;

                EnforceSpacingSync(deadlineMs, linkedCts.Token);

                EnqueuePredicateWaiter(waiter);
                try
                {
                    WriteWire(wireBuffer, offset, count);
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

                int remaining = (int)(deadlineMs - _clockMs());
                return waiter.MultiWaiter!.WaitSync(remaining, linkedCts.Token, effectiveTimeout);
            }
            catch (TimeoutException)
            {
                RemovePredicateWaiterAndDisposePartial(waiter);
                _metrics.IncrementTimeouts();
                if (VolatileCompat.Read(ref _disposed) == 0)
                {
                    FlushStaleRx();
                }
                throw;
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

        private void AcquireTxGate(int timeoutMs, CancellationToken cancellationToken)
        {
            if (!TryAcquireTxGate(timeoutMs, cancellationToken))
                throw new TimeoutException($"Timed out waiting to acquire TX gate after {timeoutMs} ms.");
        }

        private bool TryAcquireTxGate(int timeoutMs, CancellationToken cancellationToken)
        {
            return _txGate.Wait(timeoutMs, cancellationToken);
        }

        private void EnforceSpacingSync(long deadlineMs, CancellationToken cancellationToken)
        {
            int minDelay = _options.MinInterCommandDelayMs;
            if (minDelay <= 0 || _lastTxMs == long.MinValue) return;

            while (true)
            {
                long now = _clockMs();
                long remainingDelay = minDelay - (now - _lastTxMs);
                if (remainingDelay <= 0) return;

                if (deadlineMs != long.MaxValue && now >= deadlineMs)
                    throw new TimeoutException("Request timed out while waiting for MinInterCommandDelayMs.");

                cancellationToken.ThrowIfCancellationRequested();
                int sleepMs = (int)Math.Min(remainingDelay, 10);
                if (deadlineMs != long.MaxValue)
                {
                    sleepMs = (int)Math.Min(sleepMs, Math.Max(1, deadlineMs - now));
                }
                Thread.Sleep(sleepMs);
            }
        }

        private void WriteWire(byte[] buffer, int offset, int count)
        {
            _transport.Write(buffer, offset, count);
            _lastTxMs = _clockMs();
            _metrics.AddBytesSent(count);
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

        private void StartRxThreadLocked()
        {
            _started = true;
            VolatileCompat.Write(ref _lastRxChunkMs, _clockMs());
            _rxThread = new Thread(RunRxLoop)
            {
                Name = "SerialForge RX",
                IsBackground = true
            };
            _rxThread.Start();
        }

        private void RunRxLoop()
        {
            byte[] readBuf = ArrayPool<byte>.Shared.Rent(_readBufferSize);
            Exception? disconnectCause = null;

            try
            {
                while (!_disposeCts.IsCancellationRequested)
                {
                    int timeoutMs;
                    bool hasPartial;
                    lock (_rxGate)
                    {
                        if (_decoderDisposed) break;
                        timeoutMs = _decoder.SilenceTimeoutMs;
                        hasPartial = _decoder.HasPartialFrame;
                    }

                    int readWaitMs = 100;
                    if (hasPartial && timeoutMs > 0)
                    {
                        long elapsed = Math.Max(0, _clockMs() - VolatileCompat.Read(ref _lastRxChunkMs));
                        readWaitMs = Math.Max(1, Math.Min(100, timeoutMs - (int)Math.Min(elapsed, timeoutMs)));
                    }

                    int bytesRead = _transport.Read(readBuf, 0, readBuf.Length, readWaitMs);
                    if (bytesRead < 0)
                    {
                        break;
                    }

                    if (bytesRead > 0)
                    {
                        ProcessRxChunk(readBuf, bytesRead);
                    }
                    else if (hasPartial && timeoutMs > 0)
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
            catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (!_disposeCts.IsCancellationRequested)
                {
                    disconnectCause = ex;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(readBuf);
                OnTransportTerminated(disconnectCause);
            }
        }

        private void ProcessRxChunk(byte[] buffer, int count)
        {
            _metrics.AddBytesReceived(count);
            long now = _clockMs();
            VolatileCompat.Write(ref _lastRxChunkMs, now);

            lock (_rxGate)
            {
                if (_decoderDisposed) return;
                _decoder.Feed(new ReadOnlyByteSlice(buffer, 0, count), now, _onFrameCallback);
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
                        _pendingMatched.Add(new MatchedItem(pw.SingleWaiter!, frame.ToLease()));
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
                        _pendingBatches ??= new List<BatchDispatchItem>(2);
                        _pendingBatches.Add(new BatchDispatchItem(pw.MultiWaiter!, batch, null));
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
                        _pendingBatches ??= new List<BatchDispatchItem>(2);
                        _pendingBatches.Add(new BatchDispatchItem(
                            pw.MultiWaiter!,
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
                _pendingMatched.Add(new MatchedItem(waiter, frame.ToLease()));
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
            List<MatchedItem>? matched = null;
            List<BatchDispatchItem>? batches = null;
            List<FrameLease>? observedOnly = null;
            List<FrameLease>? anomalies = null;
            List<FrameLease>? unsolicited = null;
            List<Exception>? errors = null;

            lock (_rxGate)
            {
                if (_pendingMatched.Count > 0)
                {
                    matched = _pendingMatched;
                    _pendingMatched = Interlocked.Exchange(ref _spareMatched, null) ?? new List<MatchedItem>(4);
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
                        if (!item.Waiter.TrySetResult(item.Lease))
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
                        b.Waiter.TrySetException(b.Error);
                    }
                    else if (b.Batch != null && !b.Waiter.TrySetResult(b.Batch))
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
            VolatileCompat.Write(ref _callbackThreadId, Thread.CurrentThread.ManagedThreadId);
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
                VolatileCompat.Write(ref _callbackThreadId, prevThreadId);
            }
        }

        private void ReportCallbackException(Exception ex)
        {
            var handler = CallbackException;
            if (handler == null) return;

            int prevThreadId = _callbackThreadId;
            VolatileCompat.Write(ref _callbackThreadId, Thread.CurrentThread.ManagedThreadId);
            try
            {
                handler.Invoke(ex);
            }
            catch
            {
            }
            finally
            {
                VolatileCompat.Write(ref _callbackThreadId, prevThreadId);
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
                fireEvent = VolatileCompat.Read(ref _disposed) == 0;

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
                allWaiters[i].TrySetException(err);
            }

            if (allPredicateWaiters != null)
            {
                for (int i = 0; i < allPredicateWaiters.Count; i++)
                {
                    PredicateWaiter pw = allPredicateWaiters[i];
                    pw.SingleWaiter?.TrySetException(err);
                    pw.MultiWaiter?.TrySetException(err);
                }
            }

            _unsolicitedQueue?.Complete(err);

            if (fireEvent)
            {
                var handler = Disconnected;
                if (handler != null)
                {
                    int prevThreadId = _callbackThreadId;
                    VolatileCompat.Write(ref _callbackThreadId, Thread.CurrentThread.ManagedThreadId);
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
                        VolatileCompat.Write(ref _callbackThreadId, prevThreadId);
                    }
                }
            }
        }

        private void ThrowIfDisposed()
        {
            if (VolatileCompat.Read(ref _disposed) != 0)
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

            Thread? rxThread = _rxThread;
            if (rxThread != null &&
                rxThread.IsAlive &&
                VolatileCompat.Read(ref _callbackThreadId) != Thread.CurrentThread.ManagedThreadId)
            {
                try
                {
                    rxThread.Join(2000);
                }
                catch
                {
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
            if (rxThread == null || !rxThread.IsAlive)
            {
                _disposeCts.Dispose();
            }
        }
    }
}
