using System;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using Xunit;

namespace SerialForge.Tests
{
    public class FrameReaderWriterTests
    {
        [Fact]
        public void FrameWriterAndReader_RoundTripAllPrimitives_LittleAndBigEndian()
        {
            byte[] buf = new byte[128];
            var w = new FrameWriter(buf, Endianness.Little);
            w.WriteByte(0xAB);
            w.WriteSByte(-42);
            w.WriteUInt16LE(0x1234);
            w.WriteInt16BE(-12345);
            w.WriteUInt32LE(0xDEAD_BEEFu);
            w.WriteInt32BE(-987654321);
            w.WriteUInt64LE(0x01234567_89ABCDEFul);
            w.WriteInt64BE(-112233445566778899L);
            w.WriteSingleLE(12.5f);
            w.WriteSingleBE(-3.75f);
            w.WriteDoubleLE(12345.6789);
            w.WriteDoubleBE(-98765.4321);
            w.WriteAsciiFixed("SF-05", 8);
            w.WriteZeroPad(2);
            w.WriteChecksum(ChecksumAlgorithm.Crc16Modbus, startOffset: 0, length: w.Position);

            int writtenLen = w.Position;
            Assert.True(ChecksumSpec.Crc16Modbus(0, targetOffset: -2).Verify(buf.AsSpan(0, writtenLen)));

            var r = new FrameReader(buf.AsSpan(0, writtenLen), Endianness.Little);
            Assert.Equal((byte)0xAB, r.ReadByte());
            Assert.Equal((sbyte)-42, r.ReadSByte());
            Assert.Equal((ushort)0x1234, r.ReadUInt16LE());
            Assert.Equal((short)-12345, r.ReadInt16BE());
            Assert.Equal(0xDEAD_BEEFu, r.ReadUInt32LE());
            Assert.Equal(-987654321, r.ReadInt32BE());
            Assert.Equal(0x01234567_89ABCDEFul, r.ReadUInt64LE());
            Assert.Equal(-112233445566778899L, r.ReadInt64BE());
            Assert.Equal(12.5f, r.ReadSingleLE());
            Assert.Equal(-3.75f, r.ReadSingleBE());
            Assert.Equal(12345.6789, r.ReadDoubleLE());
            Assert.Equal(-98765.4321, r.ReadDoubleBE());
            Assert.Equal("SF-05", r.ReadAsciiZ(8));
            r.Skip(2);
            Assert.Equal(2, r.Remaining);
            Assert.True(r.TryReadUInt16(out _));
            Assert.False(r.TryReadByte(out _));
        }

        [Fact]
        public void HexCodec_ParsesAndFormatsCorrectly()
        {
            byte[] parsed = HexCodec.FromHex("0xAA-55 01:0A FF");
            Assert.Equal(new byte[] { 0xAA, 0x55, 0x01, 0x0A, 0xFF }, parsed);
            Assert.Equal("AA-55-01-0A-FF", HexCodec.ToHex(parsed));
            Assert.Equal("AA55010AFF", HexCodec.ToHex(parsed, ""));
            Assert.False(HexCodec.TryFromHex("AA-5", out _));
            Assert.False(HexCodec.TryFromHex("ZZ", out _));
        }
    }
}
