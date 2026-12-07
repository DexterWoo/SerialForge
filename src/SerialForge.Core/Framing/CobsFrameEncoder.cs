using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;

namespace SerialForge.Core.Framing
{
    /// <summary>Encoder paired with <see cref="CobsFrameDecoder"/>.</summary>
    public sealed class CobsFrameEncoder : IFrameEncoder
    {
        private readonly byte _delimiter;
        private readonly ChecksumAlgorithm _appendChecksum;
        private readonly Endianness _checksumEndianness;

        /// <summary>Initializes a new COBS encoder.</summary>
        public CobsFrameEncoder(
            byte delimiter = 0x00,
            ChecksumAlgorithm appendChecksum = ChecksumAlgorithm.None,
            Endianness checksumEndianness = Endianness.Little)
        {
            _delimiter = delimiter;
            _appendChecksum = appendChecksum;
            _checksumEndianness = checksumEndianness;
        }

        /// <inheritdoc />
        public int GetMaxEncodedLength(int payloadLength)
        {
            int rawLength = payloadLength + ChecksumAlgorithms.GetByteWidth(_appendChecksum);
            int maxOverhead = (rawLength / 254) + 2;
            return rawLength + maxOverhead + 1;
        }

        /// <inheritdoc />
        public int Encode(ReadOnlySpan<byte> payload, Span<byte> destination)
        {
            int checksumWidth = ChecksumAlgorithms.GetByteWidth(_appendChecksum);
            if (destination.Length < payload.Length + checksumWidth + 2)
                throw new ArgumentException("Destination buffer too small for COBS frame.", nameof(destination));

            Span<byte> chkBytes = stackalloc byte[4];
            if (checksumWidth > 0)
            {
                ChecksumAlgorithms.Write(_appendChecksum, payload, chkBytes.Slice(0, checksumWidth), _checksumEndianness);
            }

            int codeIndex = 0;
            byte code = 1;
            int writeIndex = 1;

            EncodeSpan(payload, destination, ref codeIndex, ref code, ref writeIndex);
            if (checksumWidth > 0)
            {
                EncodeSpan(chkBytes.Slice(0, checksumWidth), destination, ref codeIndex, ref code, ref writeIndex);
            }

            destination[codeIndex] = (byte)(code ^ _delimiter);
            if (writeIndex >= destination.Length)
                throw new ArgumentException("Destination buffer too small for COBS frame.", nameof(destination));
            destination[writeIndex++] = _delimiter;
            return writeIndex;
        }

        private void EncodeSpan(
            ReadOnlySpan<byte> input,
            Span<byte> destination,
            ref int codeIndex,
            ref byte code,
            ref int writeIndex)
        {
            for (int i = 0; i < input.Length; i++)
            {
                byte b = input[i];
                if (code == 0xFF)
                {
                    if (writeIndex >= destination.Length)
                        throw new ArgumentException("Destination buffer too small for COBS frame.", nameof(destination));
                    destination[codeIndex] = (byte)(code ^ _delimiter);
                    codeIndex = writeIndex++;
                    code = 1;
                }

                if (b == 0)
                {
                    if (writeIndex >= destination.Length)
                        throw new ArgumentException("Destination buffer too small for COBS frame.", nameof(destination));
                    destination[codeIndex] = (byte)(code ^ _delimiter);
                    codeIndex = writeIndex++;
                    code = 1;
                }
                else
                {
                    if (writeIndex >= destination.Length)
                        throw new ArgumentException("Destination buffer too small for COBS frame.", nameof(destination));
                    destination[writeIndex++] = (byte)(b ^ _delimiter);
                    code++;
                }
            }
        }
    }
}
