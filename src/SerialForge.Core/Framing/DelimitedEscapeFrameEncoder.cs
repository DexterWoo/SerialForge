using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;

namespace SerialForge.Core.Framing
{
    /// <summary>Byte-stuffing encoder paired with <see cref="DelimitedEscapeFrameDecoder{TEscapePolicy}"/>.</summary>
    public sealed class DelimitedEscapeFrameEncoder<TEscapePolicy> : IFrameEncoder
        where TEscapePolicy : struct, IEscapePolicy
    {
        private readonly TEscapePolicy _policy;
        private readonly ChecksumAlgorithm _appendChecksum;
        private readonly Endianness _checksumEndianness;

        /// <summary>Initializes a new delimited escape encoder.</summary>
        public DelimitedEscapeFrameEncoder(
            TEscapePolicy policy,
            ChecksumAlgorithm appendChecksum = ChecksumAlgorithm.None,
            Endianness checksumEndianness = Endianness.Little)
        {
            _policy = policy;
            _appendChecksum = appendChecksum;
            _checksumEndianness = checksumEndianness;
        }

        /// <summary>Gets the configured escape policy.</summary>
        public TEscapePolicy Policy => _policy;

        /// <inheritdoc />
        public int GetMaxEncodedLength(int payloadLength)
        {
            int checksumLen = ChecksumAlgorithms.GetByteWidth(_appendChecksum);
            return 2 + ((payloadLength + checksumLen) * 2);
        }

        /// <inheritdoc />
        public int Encode(ReadOnlyByteSpan payload, ByteSpan destination)
        {
            int pos = 0;
            destination[pos++] = _policy.StartByte;

            for (int i = 0; i < payload.Length; i++)
            {
                WriteStuffedByte(payload[i], destination, ref pos);
            }

            int checksumWidth = ChecksumAlgorithms.GetByteWidth(_appendChecksum);
            if (checksumWidth > 0)
            {
                uint checksum = ChecksumAlgorithms.ComputeUInt32(_appendChecksum, payload);
                for (int i = 0; i < checksumWidth; i++)
                {
                    WriteStuffedByte(
                        ChecksumAlgorithms.GetWireByte(checksum, checksumWidth, i, _checksumEndianness),
                        destination,
                        ref pos);
                }
            }

            destination[pos++] = _policy.EndByte;
            return pos;
        }

        private void WriteStuffedByte(byte raw, ByteSpan destination, ref int pos)
        {
            if (_policy.TryEncode(raw, out byte prefix, out byte token))
            {
                destination[pos++] = prefix;
                destination[pos++] = token;
            }
            else
            {
                destination[pos++] = raw;
            }
        }
    }
}
