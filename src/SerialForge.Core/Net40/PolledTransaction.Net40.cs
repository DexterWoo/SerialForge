using System;
using System.Threading;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;

namespace SerialForge.Core.Session
{
    /// <summary>Outcome of a <see cref="PolledTransactionBuilder{TStatus}"/> execution on <c>net40</c>.</summary>
    public readonly struct PolledTransactionResult<TStatus>
    {
        internal PolledTransactionResult(
            bool succeeded,
            bool abortedByFault,
            int faultCode,
            TStatus lastStatus,
            int attemptsUsed,
            int totalPolls)
        {
            Succeeded = succeeded;
            AbortedByFault = abortedByFault;
            FaultCode = faultCode;
            LastStatus = lastStatus;
            AttemptsUsed = attemptsUsed;
            TotalPolls = totalPolls;
        }

        /// <summary>Gets whether the confirmation predicate succeeded.</summary>
        public bool Succeeded { get; }

        /// <summary>Gets whether execution short-circuited due to an abort/fault predicate.</summary>
        public bool AbortedByFault { get; }

        /// <summary>Gets the extracted device fault code when <see cref="AbortedByFault"/> is <c>true</c>.</summary>
        public int FaultCode { get; }

        /// <summary>Gets the last decoded status sample.</summary>
        public TStatus LastStatus { get; }

        /// <summary>Gets how many trigger attempts were executed.</summary>
        public int AttemptsUsed { get; }

        /// <summary>Gets the total number of status polls issued across all attempts.</summary>
        public int TotalPolls { get; }
    }

    /// <summary>First stage of a fluent trigger-and-poll hardware transaction on <c>net40</c>.</summary>
    public sealed class TriggerStep
    {
        private readonly Action<CancellationToken> _sendTrigger;
        private readonly ProtocolSession _session;

        internal TriggerStep(Action<CancellationToken> sendTrigger, ProtocolSession session)
        {
            _sendTrigger = sendTrigger;
            _session = session;
        }

        /// <summary>Configures status polling using an encoded request payload and <see cref="FrameViewDecoder{TResponse}"/>.</summary>
        public PolledTransactionBuilder<TStatus> PollStatus<TStatus>(
            ReadOnlyByteSlice statusRequestPayload,
            FrameMatchKey statusKey,
            FrameViewDecoder<TStatus> decodeStatus)
        {
            if (decodeStatus == null) throw new ArgumentNullException(nameof(decodeStatus));
            byte[] copy = statusRequestPayload.ToArray();
            return new PolledTransactionBuilder<TStatus>(
                _sendTrigger,
                (_, timeoutMs, ct) => _session.Request(copy, statusKey, decodeStatus, timeoutMs, ct));
        }

        /// <summary>Configures status polling using a per-poll request factory and <see cref="FrameViewDecoder{TResponse}"/>.</summary>
        public PolledTransactionBuilder<TStatus> PollStatus<TStatus>(
            Func<int, StatusPollRequest> statusRequestFactory,
            FrameViewDecoder<TStatus> decodeStatus)
        {
            if (statusRequestFactory == null) throw new ArgumentNullException(nameof(statusRequestFactory));
            if (decodeStatus == null) throw new ArgumentNullException(nameof(decodeStatus));
            return new PolledTransactionBuilder<TStatus>(
                _sendTrigger,
                (pollIndex, timeoutMs, ct) =>
                {
                    StatusPollRequest req = statusRequestFactory(pollIndex);
                    return _session.Request(req.Payload, req.MatchKey, decodeStatus, timeoutMs, ct);
                });
        }

        /// <summary>Configures status polling using an encoded request payload and <see cref="FrameReaderDecoder{TResponse}"/>.</summary>
        public PolledTransactionBuilder<TStatus> PollStatus<TStatus>(
            ReadOnlyByteSlice statusRequestPayload,
            FrameMatchKey statusKey,
            FrameReaderDecoder<TStatus> decodeStatus,
            Endianness endianness = Endianness.Little)
        {
            if (decodeStatus == null) throw new ArgumentNullException(nameof(decodeStatus));
            byte[] copy = statusRequestPayload.ToArray();
            return new PolledTransactionBuilder<TStatus>(
                _sendTrigger,
                (_, timeoutMs, ct) => _session.Request(copy, statusKey, decodeStatus, endianness, timeoutMs, ct));
        }

        /// <summary>Configures status polling using a per-poll request factory and <see cref="FrameReaderDecoder{TResponse}"/>.</summary>
        public PolledTransactionBuilder<TStatus> PollStatus<TStatus>(
            Func<int, StatusPollRequest> statusRequestFactory,
            FrameReaderDecoder<TStatus> decodeStatus,
            Endianness endianness = Endianness.Little)
        {
            if (statusRequestFactory == null) throw new ArgumentNullException(nameof(statusRequestFactory));
            if (decodeStatus == null) throw new ArgumentNullException(nameof(decodeStatus));
            return new PolledTransactionBuilder<TStatus>(
                _sendTrigger,
                (pollIndex, timeoutMs, ct) =>
                {
                    StatusPollRequest req = statusRequestFactory(pollIndex);
                    return _session.Request(req.Payload, req.MatchKey, decodeStatus, endianness, timeoutMs, ct);
                });
        }

        /// <summary>Configures status polling using a custom raw request encoder.</summary>
        public PolledTransactionBuilder<TStatus> PollRawStatus<TState, TStatus>(
            int requestLength,
            TState state,
            CustomFrameEncoder<TState> encodeRequest,
            FrameMatchKey statusKey,
            FrameViewDecoder<TStatus> decodeStatus)
        {
            if (requestLength <= 0) throw new ArgumentOutOfRangeException(nameof(requestLength));
            if (encodeRequest == null) throw new ArgumentNullException(nameof(encodeRequest));
            if (decodeStatus == null) throw new ArgumentNullException(nameof(decodeStatus));
            return new PolledTransactionBuilder<TStatus>(
                _sendTrigger,
                (_, timeoutMs, ct) => _session.RequestRaw(requestLength, state, encodeRequest, statusKey, decodeStatus, timeoutMs, ct));
        }
    }

    /// <summary>Configures confirmation/abort predicates and executes a synchronous trigger-and-poll transaction on <c>net40</c>.</summary>
    public sealed class PolledTransactionBuilder<TStatus>
    {
        private readonly Action<CancellationToken> _sendTrigger;
        private readonly Func<int, int?, CancellationToken, TStatus> _pollOnce;
        private Func<TStatus, bool>? _confirmPredicate;
        private Func<TStatus, bool>? _abortPredicate;
        private Func<TStatus, int>? _faultCodeExtractor;
        private Action<TStatus>? _onPoll;

        internal PolledTransactionBuilder(
            Action<CancellationToken> sendTrigger,
            Func<int, int?, CancellationToken, TStatus> pollOnce)
        {
            _sendTrigger = sendTrigger;
            _pollOnce = pollOnce;
        }

        /// <summary>Sets the predicate indicating the device has reached the desired target state.</summary>
        public PolledTransactionBuilder<TStatus> ConfirmWhen(Func<TStatus, bool> predicate)
        {
            _confirmPredicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            return this;
        }

        /// <summary>Sets a fault predicate that immediately short-circuits polling and retries.</summary>
        public PolledTransactionBuilder<TStatus> AbortWhen(
            Func<TStatus, bool> predicate,
            Func<TStatus, int>? faultCodeExtractor = null)
        {
            _abortPredicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            _faultCodeExtractor = faultCodeExtractor;
            return this;
        }

        /// <summary>Registers an optional callback invoked with each decoded status sample.</summary>
        public PolledTransactionBuilder<TStatus> OnPoll(Action<TStatus> callback)
        {
            _onPoll = callback;
            return this;
        }

        /// <summary>Executes the trigger-and-poll state machine synchronously.</summary>
        public PolledTransactionResult<TStatus> Execute(
            int pollIntervalMs = 250,
            int maxPollsPerAttempt = 10,
            int maxAttempts = 1,
            int? pollTimeoutMs = null,
            bool ignoreTransientPollTimeouts = true,
            CancellationToken cancellationToken = default)
        {
            if (_confirmPredicate == null)
                throw new InvalidOperationException("ConfirmWhen(...) must be configured before Execute.");
            if (pollIntervalMs < 0) throw new ArgumentOutOfRangeException(nameof(pollIntervalMs));
            if (maxPollsPerAttempt <= 0) throw new ArgumentOutOfRangeException(nameof(maxPollsPerAttempt));
            if (maxAttempts <= 0) throw new ArgumentOutOfRangeException(nameof(maxAttempts));

            TStatus lastStatus = default!;
            int totalPolls = 0;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _sendTrigger(cancellationToken);

                for (int poll = 1; poll <= maxPollsPerAttempt; poll++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (pollIntervalMs > 0)
                    {
                        SleepCancellable(pollIntervalMs, cancellationToken);
                    }

                    totalPolls++;
                    TStatus status;
                    try
                    {
                        status = _pollOnce(totalPolls, pollTimeoutMs, cancellationToken);
                    }
                    catch (TimeoutException) when (ignoreTransientPollTimeouts)
                    {
                        continue;
                    }

                    lastStatus = status;
                    _onPoll?.Invoke(status);

                    if (_abortPredicate != null && _abortPredicate(status))
                    {
                        int code = _faultCodeExtractor != null ? _faultCodeExtractor(status) : -1;
                        return new PolledTransactionResult<TStatus>(
                            succeeded: false,
                            abortedByFault: true,
                            faultCode: code,
                            lastStatus: lastStatus,
                            attemptsUsed: attempt,
                            totalPolls: totalPolls);
                    }

                    if (_confirmPredicate(status))
                    {
                        return new PolledTransactionResult<TStatus>(
                            succeeded: true,
                            abortedByFault: false,
                            faultCode: 0,
                            lastStatus: lastStatus,
                            attemptsUsed: attempt,
                            totalPolls: totalPolls);
                    }
                }
            }

            return new PolledTransactionResult<TStatus>(
                succeeded: false,
                abortedByFault: false,
                faultCode: 0,
                lastStatus: lastStatus,
                attemptsUsed: maxAttempts,
                totalPolls: totalPolls);
        }

        private static void SleepCancellable(int delayMs, CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled)
            {
                Thread.Sleep(delayMs);
                return;
            }

            int remaining = delayMs;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int slice = Math.Min(remaining, 25);
                Thread.Sleep(slice);
                remaining -= slice;
            }
        }
    }
}
