using System;

namespace SerialForge.Core.Framing
{
    /// <summary>Streaming stateful frame decoder that reassembles byte chunks into <see cref="FrameView"/> instances.</summary>
    public interface IFrameDecoder : IDisposable
    {
        /// <summary>Gets whether the decoder currently buffers an incomplete frame.</summary>
        bool HasPartialFrame { get; }

        /// <summary>Gets the configured inter-byte or idle-gap timeout in milliseconds (0 disables timeout flushing).</summary>
        int SilenceTimeoutMs { get; }

        /// <summary>Feeds a chunk of wire bytes captured at <paramref name="nowMs"/> and emits any completed or anomalous frames.</summary>
        void Feed(ReadOnlySpan<byte> chunk, long nowMs, FrameCallback onFrame);

        /// <summary>Flushes a buffered frame if <see cref="SilenceTimeoutMs"/> has elapsed as of <paramref name="nowMs"/>.</summary>
        bool TryFlushTimeout(long nowMs, FrameCallback onFrame);

        /// <summary>Discards any partial buffered state and returns to the initial state.</summary>
        void Reset();
    }
}
