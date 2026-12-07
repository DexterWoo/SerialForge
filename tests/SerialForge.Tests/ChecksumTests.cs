using System;
using System.Text;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using Xunit;

namespace SerialForge.Tests
{
    public class ChecksumTests
    {
        private static readonly byte[] StandardVector = Encoding.ASCII.GetBytes("123456789");

        [Fact]
        public void AllChecksumAlgorithms_MatchStandardTestVectors()
        {
            Assert.Equal((byte)0xDD, ChecksumAlgorithms.ComputeSum8(StandardVector));
            Assert.Equal((byte)0x31, ChecksumAlgorithms.ComputeXor8(StandardVector));
            Assert.Equal((byte)0x23, ChecksumAlgorithms.ComputeTwosComplement8(StandardVector));
            Assert.Equal((ushort)0x01DD, ChecksumAlgorithms.ComputeSum16(StandardVector));
            Assert.Equal((byte)0xF4, ChecksumAlgorithms.ComputeCrc8(StandardVector));
            Assert.Equal((byte)0xA1, ChecksumAlgorithms.ComputeCrc8Maxim(StandardVector));
            Assert.Equal((ushort)0x4B37, ChecksumAlgorithms.ComputeCrc16Modbus(StandardVector));
            Assert.Equal((ushort)0x29B1, ChecksumAlgorithms.ComputeCrc16CcittFalse(StandardVector));
            Assert.Equal((ushort)0x31C3, ChecksumAlgorithms.ComputeCrc16Xmodem(StandardVector));
            Assert.Equal((ushort)0x2189, ChecksumAlgorithms.ComputeCrc16Kermit(StandardVector));
            Assert.Equal(0xCBF43926u, ChecksumAlgorithms.ComputeCrc32(StandardVector));
        }

        [Fact]
        public void ChecksumSpec_NegativeTargetOffsetsAndEndianness_ApplyAndVerify()
        {
            byte[] frame = new byte[StandardVector.Length + 2];
            StandardVector.CopyTo(frame, 0);

            var modbusLe = ChecksumSpec.Crc16Modbus(startOffset: 0, targetOffset: -2, endianness: Endianness.Little);
            modbusLe.Apply(frame);
            Assert.Equal((byte)0x37, frame[frame.Length - 2]);
            Assert.Equal((byte)0x4B, frame[frame.Length - 1]);
            Assert.True(modbusLe.Verify(frame));

            frame[0] ^= 0x01;
            Assert.False(modbusLe.Verify(frame));

            byte[] crc32Frame = new byte[StandardVector.Length + 4];
            StandardVector.CopyTo(crc32Frame, 0);
            var crc32Be = ChecksumSpec.Crc32(startOffset: 0, targetOffset: -4, endianness: Endianness.Big);
            crc32Be.Apply(crc32Frame);
            Assert.Equal(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }, crc32Frame.AsSpan(crc32Frame.Length - 4).ToArray());
            Assert.True(crc32Be.Verify(crc32Frame));
        }

        [Fact]
        public void ChecksumSpec_VerifyOutOfBounds_ReturnsFalseSafely()
        {
            byte[] tiny = { 0x01 };
            Assert.False(ChecksumSpec.Crc16Modbus(startOffset: 0, targetOffset: -2).Verify(tiny));
            Assert.False(ChecksumSpec.Sum8(startOffset: 5, length: 2, targetOffset: 7).Verify(tiny));
        }
    }
}
