using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;
using SerialForge.Core.Transport;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Compile-time migration guidance extensions shown only when code written for the modern
    /// <c>net462</c>/<c>netstandard2.0</c>/<c>net8.0</c> async API is pasted into a <c>net40</c> project.
    /// Hidden from normal IntelliSense via <see cref="EditorBrowsableAttribute"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class ModernToNet40MigrationHints
    {
        /// <summary>Migration hint for modern <c>ProtocolSession.StartAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG101: 'StartAsync(...)' is unavailable on net40 (Windows XP). Use 'session.Start()' instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig101", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task StartAsync(this ProtocolSession session, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use Start() on net40.");

        /// <summary>Migration hint for modern <c>ProtocolSession.SendAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG102: 'SendAsync(...)' is unavailable on net40 (Windows XP). Use 'session.Send(payload, cancellationToken)' instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig102", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task SendAsync(this ProtocolSession session, ReadOnlyByteSlice payload, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use Send(...) on net40.");

        /// <summary>Migration hint for modern <c>ProtocolSession.SendRawAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG102: 'SendRawAsync(...)' is unavailable on net40 (Windows XP). Use 'session.SendRaw(...)' instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig102", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task SendRawAsync(this ProtocolSession session, ReadOnlyByteSlice wireBytes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use SendRaw(...) on net40.");

        /// <summary>Migration hint for modern <c>ProtocolSession.RequestRawAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG103: 'RequestRawAsync(...)' is unavailable on net40 (Windows XP). Use 'session.RequestRaw(...)' (or wrap in Task.Factory.StartNew) instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig103", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task<TResponse> RequestRawAsync<TState, TResponse>(this ProtocolSession session, int frameLength, TState state, CustomFrameEncoder<TState> encodeFrame, FrameMatchKey expectedKey, FrameViewDecoder<TResponse> decodeResponse, int? timeoutMs = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use RequestRaw(...) on net40.");

        /// <summary>Migration hint for modern <c>ProtocolSession.RequestUntilAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG104: 'RequestUntilAsync(...)' is unavailable on net40 (Windows XP). Use 'session.RequestUntil(...)' instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig104", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task<FrameBatch> RequestUntilAsync(this ProtocolSession session, ReadOnlyByteSlice payload, FramePredicate match, FramePredicate isTerminal, int maxFrames = 64, int? timeoutMs = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use RequestUntil(...) on net40.");

        /// <summary>Migration hint for modern <c>ProtocolSession.ReadUnsolicitedFrameAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG105: 'ReadUnsolicitedFrameAsync(...)' is unavailable on net40 (Windows XP). Use 'session.TryReadUnsolicited(out var lease, timeoutMs)' or subscribe to 'session.FrameReceived' / 'session.UnsolicitedFrameReceived'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig105", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task<FrameLease> ReadUnsolicitedFrameAsync(this ProtocolSession session, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use TryReadUnsolicited(...) on net40.");

        /// <summary>Migration hint for modern <c>ProtocolSession.ReadAllUnsolicitedAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG105: 'ReadAllUnsolicitedAsync(...)' requires IAsyncEnumerable (.NET 8+). On net40, use 'session.TryReadUnsolicited(out var lease, timeoutMs)' in a loop or subscribe to 'session.FrameReceived' / 'session.UnsolicitedFrameReceived'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig105", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IEnumerable<FrameLease> ReadAllUnsolicitedAsync(this ProtocolSession session, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use TryReadUnsolicited(...) or FrameReceived on net40.");

        /// <summary>Migration hint for modern <c>PolledTransactionBuilder.ExecuteAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG106: 'ExecuteAsync(...)' is unavailable on net40 (Windows XP). Use 'builder.Execute(...)' instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig106", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task<PolledTransactionResult<TStatus>> ExecuteAsync<TStatus>(this PolledTransactionBuilder<TStatus> builder, int pollIntervalMs = 250, int maxPollsPerAttempt = 10, int maxAttempts = 1, int? pollTimeoutMs = null, bool ignoreTransientPollTimeouts = true, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use Execute(...) on net40.");

        /// <summary>Migration hint for modern <c>IByteTransport.OpenAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG107: 'OpenAsync(...)' is unavailable on net40 (Windows XP). Use 'transport.Open()' instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig107", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task OpenAsync(this IByteTransport transport, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use Open() on net40.");

        /// <summary>Migration hint for modern <c>IByteTransport.CloseAsync(...)</c> when targeting <c>net40</c>.</summary>
        [Obsolete("SFMIG107: 'CloseAsync(...)' is unavailable on net40 (Windows XP). Use 'transport.Close()' instead. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig107", error: true)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Task CloseAsync(this IByteTransport transport, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use Close() on net40.");
    }
}
