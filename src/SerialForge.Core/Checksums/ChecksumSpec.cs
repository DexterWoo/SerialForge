using System;
using SerialForge.Core.Buffers;

namespace SerialForge.Core.Checksums
{
    /// <summary>Custom checksum validator delegate invoked over a decoded frame span.</summary>
    public delegate bool FrameChecksumVerifier(ReadOnlySpan<byte> frame);

    /// <summary>
    /// Describes a checksum/CRC calculation region and target location within a frame.
    /// Negative <see cref="TargetOffset"/> counts backwards from the end of the frame (e.g. <c>-2</c> for trailing 16-bit CRC).
    /// </summary>
    public readonly struct ChecksumSpec : IEquatable<ChecksumSpec>
    {
        /// <summary>Initializes a checksum region specification.</summary>
        public ChecksumSpec(
            ChecksumAlgorithm algorithm,
            int startOffset = 0,
            int? length = null,
            int targetOffset = -1,
            Endianness endianness = Endianness.Little)
        {
            Algorithm = algorithm;
            StartOffset = startOffset;
            Length = length;
            TargetOffset = targetOffset;
            Endianness = endianness;
        }

        /// <summary>Gets the checksum algorithm.</summary>
        public ChecksumAlgorithm Algorithm { get; }

        /// <summary>Gets the inclusive start offset of the checksummed byte region.</summary>
        public int StartOffset { get; }

        /// <summary>Gets the optional byte length of the checksummed region (when null, extends up to <see cref="TargetOffset"/>).</summary>
        public int? Length { get; }

        /// <summary>Gets the target byte offset where the checksum is stored (negative values count from frame end).</summary>
        public int TargetOffset { get; }

        /// <summary>Gets the byte ordering used for multi-byte checksum values.</summary>
        public Endianness Endianness { get; }

        /// <summary>Gets the byte width of <see cref="Algorithm"/>.</summary>
        public int ByteWidth => ChecksumAlgorithms.GetByteWidth(Algorithm);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Sum8"/> specification.</summary>
        public static ChecksumSpec Sum8(int startOffset, int length, int targetOffset) =>
            new ChecksumSpec(ChecksumAlgorithm.Sum8, startOffset, length, targetOffset);

        /// <summary>Creates a trailing <see cref="ChecksumAlgorithm.Sum8"/> specification.</summary>
        public static ChecksumSpec Sum8Trailing(int startOffset = 0, int targetOffset = -1) =>
            new ChecksumSpec(ChecksumAlgorithm.Sum8, startOffset, null, targetOffset);

        /// <summary>Creates an <see cref="ChecksumAlgorithm.Xor8"/> specification.</summary>
        public static ChecksumSpec Xor8(int startOffset, int length, int targetOffset) =>
            new ChecksumSpec(ChecksumAlgorithm.Xor8, startOffset, length, targetOffset);

        /// <summary>Creates a trailing <see cref="ChecksumAlgorithm.Xor8"/> specification.</summary>
        public static ChecksumSpec Xor8Trailing(int startOffset = 0, int targetOffset = -1) =>
            new ChecksumSpec(ChecksumAlgorithm.Xor8, startOffset, null, targetOffset);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.TwosComplement8"/> specification.</summary>
        public static ChecksumSpec TwosComplement8(int startOffset, int length, int targetOffset) =>
            new ChecksumSpec(ChecksumAlgorithm.TwosComplement8, startOffset, length, targetOffset);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Sum16"/> specification.</summary>
        public static ChecksumSpec Sum16(int startOffset = 0, int? length = null, int targetOffset = -2, Endianness endianness = Endianness.Little) =>
            new ChecksumSpec(ChecksumAlgorithm.Sum16, startOffset, length, targetOffset, endianness);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Crc8"/> specification.</summary>
        public static ChecksumSpec Crc8(int startOffset = 0, int? length = null, int targetOffset = -1) =>
            new ChecksumSpec(ChecksumAlgorithm.Crc8, startOffset, length, targetOffset);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Crc8Maxim"/> specification.</summary>
        public static ChecksumSpec Crc8Maxim(int startOffset = 0, int? length = null, int targetOffset = -1) =>
            new ChecksumSpec(ChecksumAlgorithm.Crc8Maxim, startOffset, length, targetOffset);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Crc16Modbus"/> specification.</summary>
        public static ChecksumSpec Crc16Modbus(int startOffset = 0, int? length = null, int targetOffset = -2, Endianness endianness = Endianness.Little) =>
            new ChecksumSpec(ChecksumAlgorithm.Crc16Modbus, startOffset, length, targetOffset, endianness);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Crc16CcittFalse"/> specification.</summary>
        public static ChecksumSpec Crc16CcittFalse(int startOffset = 0, int? length = null, int targetOffset = -2, Endianness endianness = Endianness.Big) =>
            new ChecksumSpec(ChecksumAlgorithm.Crc16CcittFalse, startOffset, length, targetOffset, endianness);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Crc16Xmodem"/> specification.</summary>
        public static ChecksumSpec Crc16Xmodem(int startOffset = 0, int? length = null, int targetOffset = -2, Endianness endianness = Endianness.Big) =>
            new ChecksumSpec(ChecksumAlgorithm.Crc16Xmodem, startOffset, length, targetOffset, endianness);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Crc16Kermit"/> specification.</summary>
        public static ChecksumSpec Crc16Kermit(int startOffset = 0, int? length = null, int targetOffset = -2, Endianness endianness = Endianness.Little) =>
            new ChecksumSpec(ChecksumAlgorithm.Crc16Kermit, startOffset, length, targetOffset, endianness);

        /// <summary>Creates a <see cref="ChecksumAlgorithm.Crc32"/> specification.</summary>
        public static ChecksumSpec Crc32(int startOffset = 0, int? length = null, int targetOffset = -4, Endianness endianness = Endianness.Little) =>
            new ChecksumSpec(ChecksumAlgorithm.Crc32, startOffset, length, targetOffset, endianness);

        /// <summary>Computes the checksum and writes it into <paramref name="frame"/> at <see cref="TargetOffset"/>.</summary>
        public void Apply(Span<byte> frame)
        {
            if (Algorithm == ChecksumAlgorithm.None) return;
            int width = ByteWidth;
            int targetIdx = TargetOffset >= 0 ? TargetOffset : frame.Length + TargetOffset;
            int len = Length ?? (targetIdx - StartOffset);

            if (StartOffset < 0 || len < 0 || StartOffset + len > frame.Length)
                throw new ArgumentOutOfRangeException(nameof(frame), "Checksum source region is out of frame bounds.");
            if (targetIdx < 0 || targetIdx + width > frame.Length)
                throw new ArgumentOutOfRangeException(nameof(frame), "Checksum target offset is out of frame bounds.");

            ChecksumAlgorithms.Write(Algorithm, frame.Slice(StartOffset, len), frame.Slice(targetIdx, width), Endianness);
        }

        /// <summary>Verifies that <paramref name="frame"/> matches this checksum specification.</summary>
        public bool Verify(ReadOnlySpan<byte> frame)
        {
            if (Algorithm == ChecksumAlgorithm.None) return true;
            int width = ByteWidth;
            int targetIdx = TargetOffset >= 0 ? TargetOffset : frame.Length + TargetOffset;
            int len = Length ?? (targetIdx - StartOffset);

            if (StartOffset < 0 || len < 0 || StartOffset + len > frame.Length)
                return false;
            if (targetIdx < 0 || targetIdx + width > frame.Length)
                return false;

            return ChecksumAlgorithms.Verify(Algorithm, frame.Slice(StartOffset, len), frame.Slice(targetIdx, width), Endianness);
        }

        /// <inheritdoc />
        public bool Equals(ChecksumSpec other) =>
            Algorithm == other.Algorithm &&
            StartOffset == other.StartOffset &&
            Length == other.Length &&
            TargetOffset == other.TargetOffset &&
            Endianness == other.Endianness;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is ChecksumSpec other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Algorithm;
                hash = (hash * 397) ^ StartOffset;
                hash = (hash * 397) ^ (Length ?? -1);
                hash = (hash * 397) ^ TargetOffset;
                hash = (hash * 397) ^ (int)Endianness;
                return hash;
            }
        }
    }
}
