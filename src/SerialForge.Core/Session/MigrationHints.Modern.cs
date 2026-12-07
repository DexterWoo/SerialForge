using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;
using SerialForge.Core.Transport;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Compile-time migration guidance extensions shown only when code written for the <c>net40</c>
    /// synchronous API is compiled against <c>net462</c>, <c>netstandard2.0</c>, or <c>net8.0</c>.
    /// Hidden from normal IntelliSense via <see cref="EditorBrowsableAttribute"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class Net40ToModernMigrationHints
    {
        private const string MigrationUrlFormat = "https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#{0}";

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.Start()</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG001: 'ProtocolSession.Start()' is the net40 synchronous API. On net462+/net8.0, use 'await session.StartAsync(cancellationToken)'. See docs/MIGRATION.md#sfmig001.", error: true, DiagnosticId = "SFMIG001", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG001: 'ProtocolSession.Start()' is the net40 synchronous API. On net462+/net8.0, use 'await session.StartAsync(cancellationToken)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig001", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void Start(this ProtocolSession session) =>
            throw new NotSupportedException("Use StartAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.Send(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG002: 'ProtocolSession.Send(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.SendAsync(payload, cancellationToken)'. See docs/MIGRATION.md#sfmig002.", error: true, DiagnosticId = "SFMIG002", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG002: 'ProtocolSession.Send(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.SendAsync(payload, cancellationToken)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig002", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void Send(this ProtocolSession session, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use SendAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.SendRaw(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG002: 'ProtocolSession.SendRaw(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.SendRawAsync(...)'. See docs/MIGRATION.md#sfmig002.", error: true, DiagnosticId = "SFMIG002", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG002: 'ProtocolSession.SendRaw(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.SendRawAsync(...)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig002", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SendRaw(this ProtocolSession session, ReadOnlyMemory<byte> wireBytes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use SendRawAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.RequestLease(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG003: 'ProtocolSession.RequestLease(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestLeaseAsync(...)'. See docs/MIGRATION.md#sfmig003.", error: true, DiagnosticId = "SFMIG003", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG003: 'ProtocolSession.RequestLease(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestLeaseAsync(...)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig003", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static FrameLease RequestLease(this ProtocolSession session, ReadOnlyMemory<byte> payload, FrameMatchKey expectedKey, int? timeoutMs = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use RequestLeaseAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.Request(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG003: 'ProtocolSession.Request(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestAsync(...)'. See docs/MIGRATION.md#sfmig003.", error: true, DiagnosticId = "SFMIG003", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG003: 'ProtocolSession.Request(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestAsync(...)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig003", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static TResponse Request<TResponse>(this ProtocolSession session, ReadOnlyMemory<byte> payload, FrameMatchKey expectedKey, FrameViewDecoder<TResponse> decodeResponse, int? timeoutMs = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use RequestAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.Request(...)</c> with <see cref="FrameReaderDecoder{TResponse}"/>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG003: 'ProtocolSession.Request(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestAsync(...)'. See docs/MIGRATION.md#sfmig003.", error: true, DiagnosticId = "SFMIG003", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG003: 'ProtocolSession.Request(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestAsync(...)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig003", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static TResponse Request<TResponse>(this ProtocolSession session, ReadOnlyMemory<byte> payload, FrameMatchKey expectedKey, FrameReaderDecoder<TResponse> decodeReader, Endianness endianness = Endianness.Little, int? timeoutMs = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use RequestAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.RequestRaw(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG003: 'ProtocolSession.RequestRaw(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestRawAsync(...)'. See docs/MIGRATION.md#sfmig003.", error: true, DiagnosticId = "SFMIG003", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG003: 'ProtocolSession.RequestRaw(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestRawAsync(...)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig003", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static TResponse RequestRaw<TState, TResponse>(this ProtocolSession session, int frameLength, TState state, CustomFrameEncoder<TState> encodeFrame, FrameMatchKey expectedKey, FrameViewDecoder<TResponse> decodeResponse, int? timeoutMs = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use RequestRawAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.RequestUntil(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG004: 'ProtocolSession.RequestUntil(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestUntilAsync(...)'. See docs/MIGRATION.md#sfmig004.", error: true, DiagnosticId = "SFMIG004", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG004: 'ProtocolSession.RequestUntil(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.RequestUntilAsync(...)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig004", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static FrameBatch RequestUntil(this ProtocolSession session, ReadOnlyMemory<byte> payload, FramePredicate match, FramePredicate isTerminal, int maxFrames = 64, int? timeoutMs = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use RequestUntilAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>ProtocolSession.TryReadUnsolicited(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG005: 'ProtocolSession.TryReadUnsolicited(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.ReadUnsolicitedFrameAsync(ct)' or 'await foreach (var f in session.ReadAllUnsolicitedAsync(ct))'. See docs/MIGRATION.md#sfmig005.", error: true, DiagnosticId = "SFMIG005", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG005: 'ProtocolSession.TryReadUnsolicited(...)' is the net40 synchronous API. On net462+/net8.0, use 'await session.ReadUnsolicitedFrameAsync(ct)' or 'await foreach (var f in session.ReadAllUnsolicitedAsync(ct))'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig005", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static bool TryReadUnsolicited(this ProtocolSession session, out FrameLease? lease, int timeoutMs = Timeout.Infinite, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use ReadUnsolicitedFrameAsync or ReadAllUnsolicitedAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>PolledTransactionBuilder.Execute(...)</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG006: 'Execute(...)' is the net40 synchronous API. On net462+/net8.0, use 'await builder.ExecuteAsync(...)'. See docs/MIGRATION.md#sfmig006.", error: true, DiagnosticId = "SFMIG006", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG006: 'Execute(...)' is the net40 synchronous API. On net462+/net8.0, use 'await builder.ExecuteAsync(...)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig006", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static PolledTransactionResult<TState> Execute<TState>(this PolledTransactionBuilder<TState> builder, int pollIntervalMs = 250, int maxPollsPerAttempt = 10, int maxAttempts = 1, int? pollTimeoutMs = null, bool ignoreTransientPollTimeouts = true, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use ExecuteAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>IByteTransport.Open()</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG007: 'IByteTransport.Open()' is the net40 synchronous API. On net462+/net8.0, use 'await transport.OpenAsync(ct)'. See docs/MIGRATION.md#sfmig007.", error: true, DiagnosticId = "SFMIG007", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG007: 'IByteTransport.Open()' is the net40 synchronous API. On net462+/net8.0, use 'await transport.OpenAsync(ct)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig007", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void Open(this IByteTransport transport) =>
            throw new NotSupportedException("Use OpenAsync on net462+/net8.0.");

        /// <summary>Migration hint for <c>net40</c> <c>IByteTransport.Close()</c>.</summary>
#if NET8_0_OR_GREATER
        [Obsolete("SFMIG007: 'IByteTransport.Close()' is the net40 synchronous API. On net462+/net8.0, use 'await transport.CloseAsync(ct)'. See docs/MIGRATION.md#sfmig007.", error: true, DiagnosticId = "SFMIG007", UrlFormat = MigrationUrlFormat)]
#else
        [Obsolete("SFMIG007: 'IByteTransport.Close()' is the net40 synchronous API. On net462+/net8.0, use 'await transport.CloseAsync(ct)'. See https://github.com/DexterWoo/SerialForge/blob/main/docs/MIGRATION.md#sfmig007", error: true)]
#endif
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void Close(this IByteTransport transport) =>
            throw new NotSupportedException("Use CloseAsync on net462+/net8.0.");
    }
}
