using System;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Outcome of a <see cref="PolledTransactionBuilder{TState}"/> execution.
    /// </summary>
    public readonly struct PolledTransactionResult<TState>
    {
        /// <summary>Creates a new polled transaction result.</summary>
        public PolledTransactionResult(
            bool succeeded,
            TState finalState,
            int attemptsUsed,
            int pollsExecuted,
            int? faultCode = null)
        {
            Succeeded = succeeded;
            FinalState = finalState;
            AttemptsUsed = attemptsUsed;
            PollsExecuted = pollsExecuted;
            FaultCode = faultCode;
        }

        /// <summary>Gets whether the confirmation predicate succeeded.</summary>
        public bool Succeeded { get; }

        /// <summary>Gets the last decoded status state observed during polling.</summary>
        public TState FinalState { get; }

        /// <summary>Gets the number of trigger attempts executed.</summary>
        public int AttemptsUsed { get; }

        /// <summary>Gets the total number of status polls executed across all attempts.</summary>
        public int PollsExecuted { get; }

        /// <summary>Gets the optional hardware fault code returned by <see cref="PolledTransactionBuilder{TState}.AbortWhen"/>.</summary>
        public int? FaultCode { get; }

        /// <summary>Gets whether the transaction aborted early due to a device fault.</summary>
        public bool AbortedByFault => FaultCode.HasValue;
    }

    /// <summary>
    /// Entry point for fluent trigger-and-poll state-machine transactions created by <see cref="ProtocolSession.Trigger"/>.
    /// </summary>
    public readonly struct TriggerStep
    {
        private readonly Func<CancellationToken, ValueTask> _sendTrigger;
        private readonly ProtocolSession _session;

        internal TriggerStep(Func<CancellationToken, ValueTask> sendTrigger, ProtocolSession session)
        {
            _sendTrigger = sendTrigger;
            _session = session;
        }

        /// <summary>Configures status polling using a static payload and correlation key.</summary>
        public PolledTransactionBuilder<TState> PollStatus<TState>(
            ReadOnlyMemory<byte> statusPayload,
            FrameMatchKey statusKey,
            FrameViewDecoder<TState> decodeStatus)
        {
            if (decodeStatus == null) throw new ArgumentNullException(nameof(decodeStatus));
            return new PolledTransactionBuilder<TState>(
                _session,
                _sendTrigger,
                statusPayload,
                statusKey,
                null,
                decodeStatus,
                null,
                null,
                null,
                null);
        }

        /// <summary>Configures status polling using a static payload, correlation key, and <see cref="FrameReader"/> decoder.</summary>
        public PolledTransactionBuilder<TState> PollStatus<TState>(
            ReadOnlyMemory<byte> statusPayload,
            FrameMatchKey statusKey,
            FrameReaderDecoder<TState> decodeReader,
            Endianness endianness = Endianness.Little)
        {
            if (decodeReader == null) throw new ArgumentNullException(nameof(decodeReader));
            return PollStatus(
                statusPayload,
                statusKey,
                (in FrameView frame) =>
                {
                    var reader = frame.CreateReader(endianness);
                    return decodeReader(ref reader);
                });
        }

        /// <summary>
        /// Configures status polling using a per-poll factory (1-based poll index) so protocols with
        /// monotonically incrementing sequence numbers can emit a fresh payload and expected key each poll.
        /// </summary>
        public PolledTransactionBuilder<TState> PollStatus<TState>(
            Func<int, (ReadOnlyMemory<byte> Payload, FrameMatchKey MatchKey)> statusRequestFactory,
            FrameViewDecoder<TState> decodeStatus)
        {
            if (statusRequestFactory == null) throw new ArgumentNullException(nameof(statusRequestFactory));
            if (decodeStatus == null) throw new ArgumentNullException(nameof(decodeStatus));
            return new PolledTransactionBuilder<TState>(
                _session,
                _sendTrigger,
                ReadOnlyMemory<byte>.Empty,
                default,
                statusRequestFactory,
                decodeStatus,
                null,
                null,
                null,
                null);
        }

        /// <summary>
        /// Configures status polling using a cross-TFM <see cref="StatusPollRequest"/> factory (1-based poll index)
        /// compatible with both modern targets and <c>net40</c>.
        /// </summary>
        public PolledTransactionBuilder<TState> PollStatus<TState>(
            Func<int, StatusPollRequest> statusRequestFactory,
            FrameViewDecoder<TState> decodeStatus)
        {
            if (statusRequestFactory == null) throw new ArgumentNullException(nameof(statusRequestFactory));
            return PollStatus(
                poll =>
                {
                    StatusPollRequest req = statusRequestFactory(poll);
                    return (req.Payload, req.MatchKey);
                },
                decodeStatus);
        }

        /// <summary>
        /// Configures status polling using a cross-TFM <see cref="StatusPollRequest"/> factory (1-based poll index)
        /// and a <see cref="FrameReader"/> decoder.
        /// </summary>
        public PolledTransactionBuilder<TState> PollStatus<TState>(
            Func<int, StatusPollRequest> statusRequestFactory,
            FrameReaderDecoder<TState> decodeReader,
            Endianness endianness = Endianness.Little)
        {
            if (statusRequestFactory == null) throw new ArgumentNullException(nameof(statusRequestFactory));
            return PollStatus(
                poll =>
                {
                    StatusPollRequest req = statusRequestFactory(poll);
                    return (req.Payload, req.MatchKey);
                },
                decodeReader,
                endianness);
        }

        /// <summary>
        /// Configures status polling using a per-poll factory (1-based poll index) and a <see cref="FrameReader"/> decoder.
        /// </summary>
        public PolledTransactionBuilder<TState> PollStatus<TState>(
            Func<int, (ReadOnlyMemory<byte> Payload, FrameMatchKey MatchKey)> statusRequestFactory,
            FrameReaderDecoder<TState> decodeReader,
            Endianness endianness = Endianness.Little)
        {
            if (decodeReader == null) throw new ArgumentNullException(nameof(decodeReader));
            return PollStatus(
                statusRequestFactory,
                (in FrameView frame) =>
                {
                    var reader = frame.CreateReader(endianness);
                    return decodeReader(ref reader);
                });
        }
    }

    /// <summary>
    /// Fluent builder for industrial trigger-and-poll state machines with immediate fault short-circuiting.
    /// </summary>
    public readonly struct PolledTransactionBuilder<TState>
    {
        private readonly ProtocolSession _session;
        private readonly Func<CancellationToken, ValueTask> _sendTrigger;
        private readonly ReadOnlyMemory<byte> _statusPayload;
        private readonly FrameMatchKey _statusKey;
        private readonly Func<int, (ReadOnlyMemory<byte> Payload, FrameMatchKey MatchKey)>? _statusFactory;
        private readonly FrameViewDecoder<TState> _decodeStatus;
        private readonly Func<TState, bool>? _confirmPredicate;
        private readonly Func<TState, bool>? _abortPredicate;
        private readonly Func<TState, int>? _faultSelector;
        private readonly Action<TState, int, int>? _onPoll;

        internal PolledTransactionBuilder(
            ProtocolSession session,
            Func<CancellationToken, ValueTask> sendTrigger,
            ReadOnlyMemory<byte> statusPayload,
            FrameMatchKey statusKey,
            Func<int, (ReadOnlyMemory<byte> Payload, FrameMatchKey MatchKey)>? statusFactory,
            FrameViewDecoder<TState> decodeStatus,
            Func<TState, bool>? confirmPredicate,
            Func<TState, bool>? abortPredicate,
            Func<TState, int>? faultSelector,
            Action<TState, int, int>? onPoll)
        {
            _session = session;
            _sendTrigger = sendTrigger;
            _statusPayload = statusPayload;
            _statusKey = statusKey;
            _statusFactory = statusFactory;
            _decodeStatus = decodeStatus;
            _confirmPredicate = confirmPredicate;
            _abortPredicate = abortPredicate;
            _faultSelector = faultSelector;
            _onPoll = onPoll;
        }

        /// <summary>Configures the predicate that marks the transaction as succeeded.</summary>
        public PolledTransactionBuilder<TState> ConfirmWhen(Func<TState, bool> predicate) =>
            new PolledTransactionBuilder<TState>(
                _session,
                _sendTrigger,
                _statusPayload,
                _statusKey,
                _statusFactory,
                _decodeStatus,
                predicate ?? throw new ArgumentNullException(nameof(predicate)),
                _abortPredicate,
                _faultSelector,
                _onPoll);

        /// <summary>Configures a predicate that immediately aborts the transaction with an optional fault code selector.</summary>
        public PolledTransactionBuilder<TState> AbortWhen(Func<TState, bool> predicate, Func<TState, int>? faultSelector = null) =>
            new PolledTransactionBuilder<TState>(
                _session,
                _sendTrigger,
                _statusPayload,
                _statusKey,
                _statusFactory,
                _decodeStatus,
                _confirmPredicate,
                predicate ?? throw new ArgumentNullException(nameof(predicate)),
                faultSelector,
                _onPoll);

        /// <summary>Registers a progress callback invoked after each decoded status response (<c>state, attempt, totalPollCount</c>).</summary>
        public PolledTransactionBuilder<TState> OnPoll(Action<TState, int, int> callback) =>
            new PolledTransactionBuilder<TState>(
                _session,
                _sendTrigger,
                _statusPayload,
                _statusKey,
                _statusFactory,
                _decodeStatus,
                _confirmPredicate,
                _abortPredicate,
                _faultSelector,
                callback ?? throw new ArgumentNullException(nameof(callback)));

        /// <summary>Executes the trigger and status-polling loop until confirmation, fault abort, or exhaustion of attempts.</summary>
        public async Task<PolledTransactionResult<TState>> ExecuteAsync(
            int pollIntervalMs = 500,
            int maxPollsPerAttempt = 10,
            int maxAttempts = 3,
            int statusTimeoutMs = 500,
            CancellationToken cancellationToken = default)
        {
            if (_confirmPredicate == null)
                throw new InvalidOperationException("ConfirmWhen(...) must be configured before calling ExecuteAsync.");
            if (maxPollsPerAttempt <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxPollsPerAttempt));
            if (maxAttempts <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxAttempts));
            if (pollIntervalMs < 0)
                throw new ArgumentOutOfRangeException(nameof(pollIntervalMs));

            TState lastState = default!;
            int totalPolls = 0;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                await _sendTrigger(cancellationToken).ConfigureAwait(false);

                for (int poll = 0; poll < maxPollsPerAttempt; poll++)
                {
                    if (poll > 0 && pollIntervalMs > 0)
                    {
                        await Task.Delay(pollIntervalMs, cancellationToken).ConfigureAwait(false);
                    }

                    totalPolls++;
                    ReadOnlyMemory<byte> reqPayload;
                    FrameMatchKey reqKey;
                    if (_statusFactory != null)
                    {
                        (reqPayload, reqKey) = _statusFactory(totalPolls);
                    }
                    else
                    {
                        reqPayload = _statusPayload;
                        reqKey = _statusKey;
                    }

                    TState state;
                    try
                    {
                        state = await _session.RequestAsync(
                            reqPayload,
                            reqKey,
                            _decodeStatus,
                            statusTimeoutMs,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        continue;
                    }

                    lastState = state;
                    _onPoll?.Invoke(state, attempt, totalPolls);

                    if (_confirmPredicate(state))
                    {
                        return new PolledTransactionResult<TState>(true, state, attempt, totalPolls);
                    }

                    if (_abortPredicate != null && _abortPredicate(state))
                    {
                        int faultCode = _faultSelector != null ? _faultSelector(state) : -1;
                        return new PolledTransactionResult<TState>(false, state, attempt, totalPolls, faultCode);
                    }
                }
            }

            return new PolledTransactionResult<TState>(false, lastState, maxAttempts, totalPolls);
        }
    }
}
