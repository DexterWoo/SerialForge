using System;

namespace SerialForge.Core.Session
{
    /// <summary>
    /// Zero-boxing correlation key used by <see cref="ProtocolSession"/> to match incoming frames to waiting requests.
    /// </summary>
    public readonly struct FrameMatchKey : IEquatable<FrameMatchKey>
    {
        /// <summary>Initializes a correlation key from an arbitrary 64-bit value.</summary>
        public FrameMatchKey(ulong value)
        {
            Value = value;
        }

        /// <summary>Gets the underlying 64-bit key value.</summary>
        public ulong Value { get; }

        /// <summary>Gets the shared key used for single-flight (FIFO unkeyed) matching.</summary>
        public static FrameMatchKey SingleFlight => new FrameMatchKey(0);

        /// <summary>Creates a correlation key from a single byte (e.g. command code or node ID).</summary>
        public static FrameMatchKey FromByte(byte value) => new FrameMatchKey(value);

        /// <summary>Creates a correlation key combining an 8-bit command code and 8-bit sequence number.</summary>
        public static FrameMatchKey FromCommandAndSequence(byte command, byte sequence) => new FrameMatchKey(((ulong)command << 8) | sequence);

        /// <summary>Creates a correlation key from a 16-bit integer.</summary>
        public static FrameMatchKey FromUInt16(ushort value) => new FrameMatchKey(value);

        /// <summary>Creates a correlation key from a 32-bit integer.</summary>
        public static FrameMatchKey FromUInt32(uint value) => new FrameMatchKey(value);

        /// <summary>Creates a correlation key from a 64-bit integer.</summary>
        public static FrameMatchKey FromUInt64(ulong value) => new FrameMatchKey(value);

        /// <inheritdoc />
        public bool Equals(FrameMatchKey other) => Value == other.Value;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is FrameMatchKey other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public override string ToString() => $"0x{Value:X}";

        /// <summary>Compares two <see cref="FrameMatchKey"/> instances for equality.</summary>
        public static bool operator ==(FrameMatchKey left, FrameMatchKey right) => left.Equals(right);

        /// <summary>Compares two <see cref="FrameMatchKey"/> instances for inequality.</summary>
        public static bool operator !=(FrameMatchKey left, FrameMatchKey right) => !left.Equals(right);
    }
}
