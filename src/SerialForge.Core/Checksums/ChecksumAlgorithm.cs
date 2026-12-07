namespace SerialForge.Core.Checksums
{
    /// <summary>Supported built-in checksum and CRC algorithms.</summary>
    public enum ChecksumAlgorithm : byte
    {
        /// <summary>No checksum.</summary>
        None = 0,
        /// <summary>8-bit unsigned modular byte sum.</summary>
        Sum8 = 1,
        /// <summary>8-bit XOR parity of all bytes.</summary>
        Xor8 = 2,
        /// <summary>8-bit two's complement of <see cref="Sum8"/>.</summary>
        TwosComplement8 = 3,
        /// <summary>16-bit unsigned modular byte sum.</summary>
        Sum16 = 4,
        /// <summary>CRC-8/SMBus (poly 0x07, init 0x00).</summary>
        Crc8 = 5,
        /// <summary>CRC-8/Maxim-DOW (reflected poly 0x31, init 0x00).</summary>
        Crc8Maxim = 6,
        /// <summary>CRC-16/Modbus (reflected poly 0x8005, init 0xFFFF).</summary>
        Crc16Modbus = 7,
        /// <summary>CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF).</summary>
        Crc16CcittFalse = 8,
        /// <summary>CRC-16/XMODEM (poly 0x1021, init 0x0000).</summary>
        Crc16Xmodem = 9,
        /// <summary>CRC-16/KERMIT (reflected poly 0x1021, init 0x0000).</summary>
        Crc16Kermit = 10,
        /// <summary>CRC-32/ISO-HDLC (IEEE 802.3, reflected poly 0x04C11DB7).</summary>
        Crc32 = 11
    }
}
