using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using SerialForge.Core.Session;
using SerialForge.Core.Transport;
using Xunit;

namespace SerialForge.Tests
{
    public class DelimiterCobsIdleGapTests
    {
        [Fact]
        public void DelimiterDecoder_MultiByteStartAndEndSplitAcrossChunks_DecodesCleanly()
        {
            using var decoder = new DelimiterFrameDecoder(new DelimiterFrameOptions
            {
                StartDelimiter = new byte[] { 0xAA, 0x55 },
                EndDelimiter = new byte[] { 0x0D, 0x0A },
                IncludeDelimiters = false
            });

            // Noise + overlapping AA AA 55 + payload + 0D 0A + truncated start + second frame
            byte[] wire = HexCodec.FromHex("01-AA-AA-55-4F-4B-0D-0A-AA-55-42-AA-55-47-4F-0D-0A");
            var anomalies = new List<FrameAnomaly>();
            var valid = new List<string>();

            for (int i = 0; i < wire.Length; i++)
            {
                decoder.Feed(wire.AsSpan(i, 1), nowMs: 10, (in FrameView f) =>
                {
                    if (!f.IsValid) anomalies.Add(f.Anomaly);
                    else valid.Add(BinarySpanPrimitives.ReadAscii(f.Frame));
                });
            }

            Assert.Single(anomalies);
            Assert.Equal(FrameAnomaly.TruncatedBeforeNewStart, anomalies[0]);
            Assert.Equal(new[] { "OK", "GO" }, valid);
        }

        [Fact]
        public void Cobs_RoundTripShortZeroHeavyAndOver254Bytes_PlusBadOverheadDetection()
        {
            var encoder = new CobsFrameEncoder(delimiter: 0x00, appendChecksum: ChecksumAlgorithm.Crc8);
            using var decoder = new CobsFrameDecoder(new CobsOptions
            {
                Delimiter = 0x00,
                MaxFrameBytes = 1024,
                Checksum = ChecksumSpec.Crc8(startOffset: 0, targetOffset: -1)
            });

            byte[] long254PlusZero = new byte[255];
            for (int i = 0; i < 254; i++) long254PlusZero[i] = (byte)(i + 1);
            long254PlusZero[254] = 0x00;

            byte[][] cases =
            {
                Array.Empty<byte>(),
                new byte[] { 0x00 },
                new byte[] { 0x00, 0x11, 0x00, 0x00, 0x22 },
                long254PlusZero
            };

            byte[] scratch = new byte[512];
            foreach (byte[] payload in cases)
            {
                int encodedLen = encoder.Encode(payload, scratch);
                byte[]? decodedPayload = null;
                for (int i = 0; i < encodedLen; i++)
                {
                    decoder.Feed(scratch.AsSpan(i, 1), nowMs: 10, (in FrameView f) =>
                    {
                        Assert.True(f.IsValid);
                        decodedPayload = f.Frame.Slice(0, f.Frame.Length - 1).ToArray();
                    });
                }
                Assert.Equal(payload, decodedPayload);
            }

            // Corrupt COBS overhead claiming 10 bytes when only 2 bytes exist before 0x00.
            FrameAnomaly? badAnomaly = null;
            decoder.Feed(new byte[] { 0x0A, 0x11, 0x22, 0x00 }, nowMs: 20, (in FrameView f) => badAnomaly = f.Anomaly);
            Assert.Equal(FrameAnomaly.InvalidCobsEncoding, badAnomaly);
        }

        [Fact]
        public void IdleGapDecoder_TimestampJump_EmitsPreviousModbusFrame()
        {
            using var decoder = new IdleGapFrameDecoder(new IdleGapOptions
            {
                IdleGapMs = 15,
                MinFrameLength = 4,
                Checksum = ChecksumSpec.Crc16Modbus(0, targetOffset: -2)
            });

            byte[] modbusFrame1 = new byte[8];
            var w = new FrameWriter(modbusFrame1, Endianness.Big);
            w.WriteByte(0x01);
            w.WriteByte(0x03);
            w.WriteUInt16BE(0x0000);
            w.WriteUInt16BE(0x0002);
            w.WriteChecksum(ChecksumAlgorithm.Crc16Modbus, 0, 6, Endianness.Little);

            var frames = new List<byte[]>();
            decoder.Feed(modbusFrame1.AsSpan(0, 4), nowMs: 100, (in FrameView f) => frames.Add(f.ToFrameArray()));
            decoder.Feed(modbusFrame1.AsSpan(4, 4), nowMs: 105, (in FrameView f) => frames.Add(f.ToFrameArray()));
            Assert.Empty(frames);

            // Silence >= 15ms before next frame triggers emission of frame 1.
            decoder.Feed(new byte[] { 0x01, 0x04 }, nowMs: 125, (in FrameView f) =>
            {
                Assert.True(f.IsValid);
                frames.Add(f.ToFrameArray());
            });
            Assert.Single(frames);
            Assert.Equal(modbusFrame1, frames[0]);
        }

        private static byte[] BuildModbusSampleFrame()
        {
            byte[] modbusFrame = new byte[8];
            var w = new FrameWriter(modbusFrame, Endianness.Big);
            w.WriteByte(0x02);
            w.WriteByte(0x03);
            w.WriteUInt16BE(0x0010);
            w.WriteUInt16BE(0x0001);
            w.WriteChecksum(ChecksumAlgorithm.Crc16Modbus, 0, 6, Endianness.Little);
            return modbusFrame;
        }

        [Fact]
        public async Task IdleGapDecoder_ProactiveFlushInsideProtocolSession_WithoutTrailingWireBytes()
        {
            using var decoder = new IdleGapFrameDecoder(new IdleGapOptions
            {
                IdleGapMs = 30,
                MinFrameLength = 4,
                Checksum = ChecksumSpec.Crc16Modbus(0, targetOffset: -2)
            });

            byte[] modbusFrame = BuildModbusSampleFrame();

            using var loopback = new LoopbackTransport();
            await loopback.OpenAsync();
            using var session = new ProtocolSession(loopback, decoder);

            loopback.InjectRx(modbusFrame); // No subsequent bytes will ever arrive!

            using var cts = new System.Threading.CancellationTokenSource(2000);
            using FrameLease lease = await session.ReadUnsolicitedFrameAsync(cts.Token);
            Assert.True(lease.IsValid);
            Assert.Equal(modbusFrame, lease.FrameSpan.ToArray());
        }
    }
}
