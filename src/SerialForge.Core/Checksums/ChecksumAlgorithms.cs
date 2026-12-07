using System;
using SerialForge.Core.Buffers;

namespace SerialForge.Core.Checksums
{
    /// <summary>
    /// Table-driven checksum and CRC routines for common UART, Modbus, HDLC, and industrial MCU protocols.
    /// </summary>
    public static class ChecksumAlgorithms
    {
        private static readonly byte[] s_crc8Table = BuildNormal8Table(0x07);
        private static readonly byte[] s_crc8MaximTable = BuildReflected8Table(0x8C);
        private static readonly ushort[] s_crc16ModbusTable = BuildReflected16Table(0xA001);
        private static readonly ushort[] s_crc16CcittTable = BuildNormal16Table(0x1021);
        private static readonly ushort[] s_crc16KermitTable = BuildReflected16Table(0x8408);
        private static readonly uint[] s_crc32Table = BuildReflected32Table(0xEDB88320u);

        /// <summary>Returns the encoded width in bytes for <paramref name="algorithm"/>.</summary>
        public static int GetByteWidth(ChecksumAlgorithm algorithm)
        {
            switch (algorithm)
            {
                case ChecksumAlgorithm.None:
                    return 0;
                case ChecksumAlgorithm.Sum8:
                case ChecksumAlgorithm.Xor8:
                case ChecksumAlgorithm.TwosComplement8:
                case ChecksumAlgorithm.Crc8:
                case ChecksumAlgorithm.Crc8Maxim:
                    return 1;
                case ChecksumAlgorithm.Sum16:
                case ChecksumAlgorithm.Crc16Modbus:
                case ChecksumAlgorithm.Crc16CcittFalse:
                case ChecksumAlgorithm.Crc16Xmodem:
                case ChecksumAlgorithm.Crc16Kermit:
                    return 2;
                case ChecksumAlgorithm.Crc32:
                    return 4;
                default:
                    throw new ArgumentOutOfRangeException(nameof(algorithm));
            }
        }

        internal static byte GetWireByte(uint value, int width, int index, Endianness endianness)
        {
            int shift = endianness == Endianness.Little
                ? index * 8
                : (width - 1 - index) * 8;
            return unchecked((byte)(value >> shift));
        }

        /// <summary>Computes an 8-bit unsigned sum over <paramref name="data"/>.</summary>
        public static byte ComputeSum8(ReadOnlyByteSpan data)
        {
            byte acc = 0;
            for (int i = 0; i < data.Length; i++) acc = unchecked((byte)(acc + data[i]));
            return acc;
        }

        /// <summary>Computes an 8-bit XOR parity over <paramref name="data"/>.</summary>
        public static byte ComputeXor8(ReadOnlyByteSpan data)
        {
            byte acc = 0;
            for (int i = 0; i < data.Length; i++) acc ^= data[i];
            return acc;
        }

        /// <summary>Computes an 8-bit two's complement checksum over <paramref name="data"/>.</summary>
        public static byte ComputeTwosComplement8(ReadOnlyByteSpan data) =>
            unchecked((byte)(~ComputeSum8(data) + 1));

        /// <summary>Computes a 16-bit unsigned sum over <paramref name="data"/>.</summary>
        public static ushort ComputeSum16(ReadOnlyByteSpan data)
        {
            ushort acc = 0;
            for (int i = 0; i < data.Length; i++) acc = unchecked((ushort)(acc + data[i]));
            return acc;
        }

        /// <summary>Computes CRC-8/SMBus (poly 0x07, init 0x00) over <paramref name="data"/>.</summary>
        public static byte ComputeCrc8(ReadOnlyByteSpan data)
        {
            byte crc = 0x00;
            for (int i = 0; i < data.Length; i++) crc = s_crc8Table[crc ^ data[i]];
            return crc;
        }

        /// <summary>Computes CRC-8/Maxim-DOW (poly 0x31 reflected, init 0x00) over <paramref name="data"/>.</summary>
        public static byte ComputeCrc8Maxim(ReadOnlyByteSpan data)
        {
            byte crc = 0x00;
            for (int i = 0; i < data.Length; i++) crc = s_crc8MaximTable[crc ^ data[i]];
            return crc;
        }

        /// <summary>Computes CRC-16/Modbus (poly 0xA001 reflected, init 0xFFFF) over <paramref name="data"/>.</summary>
        public static ushort ComputeCrc16Modbus(ReadOnlyByteSpan data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                crc = (ushort)((crc >> 8) ^ s_crc16ModbusTable[(crc ^ data[i]) & 0xFF]);
            }
            return crc;
        }

        /// <summary>Computes CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF) over <paramref name="data"/>.</summary>
        public static ushort ComputeCrc16CcittFalse(ReadOnlyByteSpan data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                crc = (ushort)((crc << 8) ^ s_crc16CcittTable[((crc >> 8) ^ data[i]) & 0xFF]);
            }
            return crc;
        }

        /// <summary>Computes CRC-16/XMODEM (poly 0x1021, init 0x0000) over <paramref name="data"/>.</summary>
        public static ushort ComputeCrc16Xmodem(ReadOnlyByteSpan data)
        {
            ushort crc = 0x0000;
            for (int i = 0; i < data.Length; i++)
            {
                crc = (ushort)((crc << 8) ^ s_crc16CcittTable[((crc >> 8) ^ data[i]) & 0xFF]);
            }
            return crc;
        }

        /// <summary>Computes CRC-16/KERMIT (poly 0x8408 reflected, init 0x0000) over <paramref name="data"/>.</summary>
        public static ushort ComputeCrc16Kermit(ReadOnlyByteSpan data)
        {
            ushort crc = 0x0000;
            for (int i = 0; i < data.Length; i++)
            {
                crc = (ushort)((crc >> 8) ^ s_crc16KermitTable[(crc ^ data[i]) & 0xFF]);
            }
            return crc;
        }

        /// <summary>Computes standard IEEE 802.3 CRC-32 over <paramref name="data"/>.</summary>
        public static uint ComputeCrc32(ReadOnlyByteSpan data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
            {
                crc = (crc >> 8) ^ s_crc32Table[(crc ^ data[i]) & 0xFF];
            }
            return ~crc;
        }

        /// <summary>Computes the specified <paramref name="algorithm"/> as a zero-extended 32-bit unsigned integer.</summary>
        public static uint ComputeUInt32(ChecksumAlgorithm algorithm, ReadOnlyByteSpan data)
        {
            switch (algorithm)
            {
                case ChecksumAlgorithm.None: return 0;
                case ChecksumAlgorithm.Sum8: return ComputeSum8(data);
                case ChecksumAlgorithm.Xor8: return ComputeXor8(data);
                case ChecksumAlgorithm.TwosComplement8: return ComputeTwosComplement8(data);
                case ChecksumAlgorithm.Sum16: return ComputeSum16(data);
                case ChecksumAlgorithm.Crc8: return ComputeCrc8(data);
                case ChecksumAlgorithm.Crc8Maxim: return ComputeCrc8Maxim(data);
                case ChecksumAlgorithm.Crc16Modbus: return ComputeCrc16Modbus(data);
                case ChecksumAlgorithm.Crc16CcittFalse: return ComputeCrc16CcittFalse(data);
                case ChecksumAlgorithm.Crc16Xmodem: return ComputeCrc16Xmodem(data);
                case ChecksumAlgorithm.Crc16Kermit: return ComputeCrc16Kermit(data);
                case ChecksumAlgorithm.Crc32: return ComputeCrc32(data);
                default: throw new ArgumentOutOfRangeException(nameof(algorithm));
            }
        }

        /// <summary>Computes and writes the checksum for <paramref name="data"/> into <paramref name="target"/>.</summary>
        public static void Write(
            ChecksumAlgorithm algorithm,
            ReadOnlyByteSpan data,
            ByteSpan target,
            Endianness endianness = Endianness.Little)
        {
            int width = GetByteWidth(algorithm);
            if (width == 0) return;
            uint value = ComputeUInt32(algorithm, data);
            switch (width)
            {
                case 1:
                    target[0] = unchecked((byte)value);
                    break;
                case 2:
                    BinarySpanPrimitives.WriteUInt16(target, 0, unchecked((ushort)value), endianness);
                    break;
                case 4:
                    BinarySpanPrimitives.WriteUInt32(target, 0, value, endianness);
                    break;
            }
        }

        /// <summary>Verifies that <paramref name="actualTarget"/> matches the computed checksum of <paramref name="data"/>.</summary>
        public static bool Verify(
            ChecksumAlgorithm algorithm,
            ReadOnlyByteSpan data,
            ReadOnlyByteSpan actualTarget,
            Endianness endianness = Endianness.Little)
        {
            int width = GetByteWidth(algorithm);
            if (width == 0) return true;
            if (actualTarget.Length < width) return false;

            uint expected = ComputeUInt32(algorithm, data);
            switch (width)
            {
                case 1:
                    return actualTarget[0] == unchecked((byte)expected);
                case 2:
                    return BinarySpanPrimitives.ReadUInt16(actualTarget, 0, endianness) == unchecked((ushort)expected);
                case 4:
                    return BinarySpanPrimitives.ReadUInt32(actualTarget, 0, endianness) == expected;
                default:
                    return false;
            }
        }

        private static byte[] BuildNormal8Table(byte poly)
        {
            var table = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                byte crc = (byte)i;
                for (int b = 0; b < 8; b++)
                    crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ poly) : (byte)(crc << 1);
                table[i] = crc;
            }
            return table;
        }

        private static byte[] BuildReflected8Table(byte reflectedPoly)
        {
            var table = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                byte crc = (byte)i;
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1) != 0 ? (byte)((crc >> 1) ^ reflectedPoly) : (byte)(crc >> 1);
                table[i] = crc;
            }
            return table;
        }

        private static ushort[] BuildNormal16Table(ushort poly)
        {
            var table = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                ushort crc = (ushort)(i << 8);
                for (int b = 0; b < 8; b++)
                    crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ poly) : (ushort)(crc << 1);
                table[i] = crc;
            }
            return table;
        }

        private static ushort[] BuildReflected16Table(ushort reflectedPoly)
        {
            var table = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                ushort crc = (ushort)i;
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ reflectedPoly) : (ushort)(crc >> 1);
                table[i] = crc;
            }
            return table;
        }

        private static uint[] BuildReflected32Table(uint reflectedPoly)
        {
            var table = new uint[256];
            for (int i = 0; i < 256; i++)
            {
                uint crc = (uint)i;
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ reflectedPoly : (crc >> 1);
                table[i] = crc;
            }
            return table;
        }
    }
}
