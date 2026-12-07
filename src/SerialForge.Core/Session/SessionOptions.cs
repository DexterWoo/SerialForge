using System;

namespace SerialForge.Core.Session
{
    /// <summary>Configuration options controlling <see cref="ProtocolSession"/> timing, duplexing, and buffering.</summary>
    public sealed class SessionOptions
    {
        /// <summary>Minimum spacing enforced between consecutive outbound transmissions, in milliseconds.</summary>
        public int MinInterCommandDelayMs { get; set; }

        /// <summary>Default end-to-end request timeout in milliseconds when a call does not specify an override.</summary>
        public int DefaultTimeoutMs { get; set; } = 3000;

        /// <summary>Size of the pooled background RX read buffer in bytes.</summary>
        public int ReadBufferSize { get; set; } = 4096;

        /// <summary>When <c>true</c>, holds the TX gate until each request completes, fails, or times out.</summary>
        public bool HalfDuplex { get; set; }

        /// <summary>Bounded capacity of the unsolicited RX frame queue (0 disables queueing).</summary>
        public int UnsolicitedQueueCapacity { get; set; } = 64;

        /// <summary>Automatically opens the transport on session start or first request if not already open.</summary>
        public bool AutoOpenTransport { get; set; } = true;

        /// <summary>When <c>true</c>, disposing the session also closes and disposes the underlying transport.</summary>
        public bool OwnsTransport { get; set; }

        /// <summary>Optional monotonic millisecond clock override for deterministic unit testing.</summary>
        public Func<long>? ClockMs { get; set; }
    }
}
