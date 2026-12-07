using System;

namespace SerialForge.Core.Framing
{
    /// <summary>Encodes logical request payloads into wire-ready frames.</summary>
    public interface IFrameEncoder
    {
        /// <summary>Returns a conservative upper bound in wire bytes required for a payload of <paramref name="payloadLength"/> bytes.</summary>
        int GetMaxEncodedLength(int payloadLength);

        /// <summary>Encodes <paramref name="payload"/> into <paramref name="destination"/> and returns the wire byte count written.</summary>
        int Encode(ReadOnlySpan<byte> payload, Span<byte> destination);
    }

    /// <summary>Identity encoder that copies payloads directly to the wire without wrapping or escaping.</summary>
    public sealed class RawPassThroughEncoder : IFrameEncoder
    {
        /// <summary>Gets the shared singleton instance of <see cref="RawPassThroughEncoder"/>.</summary>
        public static RawPassThroughEncoder Instance { get; } = new RawPassThroughEncoder();

        /// <inheritdoc />
        public int GetMaxEncodedLength(int payloadLength) => payloadLength;

        /// <inheritdoc />
        public int Encode(ReadOnlySpan<byte> payload, Span<byte> destination)
        {
            if (destination.Length < payload.Length)
                throw new ArgumentException($"Destination ({destination.Length}B) smaller than payload ({payload.Length}B).", nameof(destination));
            payload.CopyTo(destination);
            return payload.Length;
        }
    }
}
