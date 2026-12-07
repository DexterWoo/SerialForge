using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;

namespace SerialForge.Core.Session
{
    /// <summary>Extracts a <see cref="FrameMatchKey"/> from a decoded <see cref="FrameView"/>.</summary>
    public delegate bool FrameKeyExtractor(in FrameView frame, out FrameMatchKey key);

    /// <summary>Common correlation key extractors for <see cref="ProtocolSession"/>.</summary>
    public static class FrameMatchers
    {
        private static readonly FrameKeyExtractor s_singleFlight = static (in FrameView _, out FrameMatchKey key) =>
        {
            key = FrameMatchKey.SingleFlight;
            return true;
        };

        /// <summary>Matches every valid frame to <see cref="FrameMatchKey.SingleFlight"/> (FIFO turn-taking).</summary>
        public static FrameKeyExtractor SingleFlight() => s_singleFlight;

        /// <summary>Extracts a single-byte correlation key at <paramref name="offset"/>.</summary>
        public static FrameKeyExtractor ByByte(int offset)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            return (in FrameView frame, out FrameMatchKey key) =>
            {
                var span = frame.Frame;
                if (span.Length > offset)
                {
                    key = FrameMatchKey.FromByte(span[offset]);
                    return true;
                }
                key = default;
                return false;
            };
        }

        /// <summary>Extracts a composite key combining command byte at <paramref name="commandOffset"/> and sequence byte at <paramref name="sequenceOffset"/>.</summary>
        public static FrameKeyExtractor ByCommandAndSequence(int commandOffset, int sequenceOffset)
        {
            if (commandOffset < 0) throw new ArgumentOutOfRangeException(nameof(commandOffset));
            if (sequenceOffset < 0) throw new ArgumentOutOfRangeException(nameof(sequenceOffset));
            int minLen = Math.Max(commandOffset, sequenceOffset) + 1;
            return (in FrameView frame, out FrameMatchKey key) =>
            {
                var span = frame.Frame;
                if (span.Length >= minLen)
                {
                    key = FrameMatchKey.FromCommandAndSequence(span[commandOffset], span[sequenceOffset]);
                    return true;
                }
                key = default;
                return false;
            };
        }

        /// <summary>Extracts a 16-bit correlation key at <paramref name="offset"/>.</summary>
        public static FrameKeyExtractor ByUInt16(int offset, Endianness endianness = Endianness.Little)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            return (in FrameView frame, out FrameMatchKey key) =>
            {
                var span = frame.Frame;
                if (span.Length >= offset + 2)
                {
                    key = FrameMatchKey.FromUInt16(BinarySpanPrimitives.ReadUInt16(span, offset, endianness));
                    return true;
                }
                key = default;
                return false;
            };
        }

        /// <summary>Extracts a 32-bit correlation key at <paramref name="offset"/>.</summary>
        public static FrameKeyExtractor ByUInt32(int offset, Endianness endianness = Endianness.Little)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            return (in FrameView frame, out FrameMatchKey key) =>
            {
                var span = frame.Frame;
                if (span.Length >= offset + 4)
                {
                    key = FrameMatchKey.FromUInt32(BinarySpanPrimitives.ReadUInt32(span, offset, endianness));
                    return true;
                }
                key = default;
                return false;
            };
        }

        /// <summary>Wraps a custom <see cref="FrameKeyExtractor"/> delegate.</summary>
        public static FrameKeyExtractor Custom(FrameKeyExtractor extractor) =>
            extractor ?? throw new ArgumentNullException(nameof(extractor));
    }
}
