using System;
using System.Collections.Generic;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using Xunit;

namespace SerialForge.Tests
{
    public class LengthPrefixedAndFixedDecoderTests
    {
        [Fact]
        public void LengthPrefixed_HeaderLenCrc16_OneByteFragmentsAndStickyFrames_DecodesAll()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                MaxFrameLength = 128,
                Checksum = ChecksumSpec.Crc16Modbus(startOffset: 2, targetOffset: -2)
            };

            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            byte[] wire = new byte[128];
            int n1 = encoder.Encode(new byte[] { 0x10, 0x01, 0xDE, 0xAD }, wire);
            int n2 = encoder.Encode(new byte[] { 0x20, 0x02, 0xBE, 0xEF, 0x42 }, wire.AsSpan(n1));

            // Prepend random garbage including partial sync byte 0xAA.
            byte[] stream = new byte[3 + n1 + n2];
            stream[0] = 0x13;
            stream[1] = 0xAA;
            stream[2] = 0x99;
            Buffer.BlockCopy(wire, 0, stream, 3, n1 + n2);

            var decoded = new List<byte[]>();
            for (int i = 0; i < stream.Length; i++)
            {
                decoder.Feed(stream.AsSpan(i, 1), nowMs: 10, (in FrameView f) =>
                {
                    Assert.True(f.IsValid);
                    decoded.Add(f.ToFrameArray());
                });
            }

            Assert.Equal(2, decoded.Count);
            Assert.Equal(new byte[] { 0x10, 0x01, 0xDE, 0xAD }, decoded[0].AsSpan(3, 4).ToArray());
            Assert.Equal(new byte[] { 0x20, 0x02, 0xBE, 0xEF, 0x42 }, decoded[1].AsSpan(3, 5).ToArray());
        }

        [Fact]
        public void LengthPrefixed_FalseSyncHeaderFollowedByRealFrame_ResyncsAcrossChecksumFailure()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                MaxFrameLength = 64,
                Checksum = ChecksumSpec.Sum8Trailing(startOffset: 2, targetOffset: -1),
                ResyncOnChecksumFailure = true
            };

            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            byte[] realFrame = new byte[16];
            int realLen = encoder.Encode(new byte[] { 0x33, 0x44 }, realFrame);

            // False header "AA 55 06" overlaps the start of the real frame inside those 6 fake bytes!
            byte[] stream = new byte[3 + realLen];
            stream[0] = 0xAA;
            stream[1] = 0x55;
            stream[2] = 0x06;
            Buffer.BlockCopy(realFrame, 0, stream, 3, realLen);

            var anomalies = new List<FrameAnomaly>();
            var valid = new List<byte[]>();

            decoder.Feed(stream, nowMs: 10, (in FrameView f) =>
            {
                if (!f.IsValid) anomalies.Add(f.Anomaly);
                else valid.Add(f.ToFrameArray());
            });

            Assert.Contains(FrameAnomaly.ChecksumMismatch, anomalies);
            Assert.Single(valid);
            Assert.Equal(realFrame.AsSpan(0, realLen).ToArray(), valid[0]);
        }

        [Fact]
        public void LengthPrefixed_CorruptHugeLength_EmitsInvalidLengthAndResyncs()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 2,
                LengthEndianness = Endianness.Big,
                LengthAdjustment = 4,
                MaxFrameLength = 64,
                Checksum = ChecksumSpec.Xor8Trailing(startOffset: 2, targetOffset: -1)
            };

            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            byte[] realFrame = new byte[32];
            int realLen = encoder.Encode(new byte[] { 0x77, 0x88, 0x99 }, realFrame);

            byte[] stream = new byte[4 + realLen];
            stream[0] = 0xAA;
            stream[1] = 0x55;
            stream[2] = 0xFF;
            stream[3] = 0xFF; // Invalid huge BE length
            Buffer.BlockCopy(realFrame, 0, stream, 4, realLen);

            var anomalies = new List<FrameAnomaly>();
            var valid = new List<byte[]>();

            decoder.Feed(stream, nowMs: 10, (in FrameView f) =>
            {
                if (!f.IsValid) anomalies.Add(f.Anomaly);
                else valid.Add(f.ToFrameArray());
            });

            Assert.Contains(FrameAnomaly.InvalidLength, anomalies);
            Assert.Single(valid);
            Assert.Equal(realFrame.AsSpan(0, realLen).ToArray(), valid[0]);
        }

        [Fact]
        public void FixedLength_SyncHeaderAndChecksumResync_RoundTrip()
        {
            var opts = new FixedLengthOptions
            {
                FrameLength = 8,
                SyncHeader = new byte[] { 0x55, 0xAA },
                Checksum = ChecksumSpec.Sum8Trailing(startOffset: 2, targetOffset: -1)
            };

            var encoder = new FixedLengthFrameEncoder(opts);
            using var decoder = new FixedLengthFrameDecoder(opts);

            byte[] frame = new byte[8];
            encoder.Encode(new byte[] { 0x01, 0x02, 0x03 }, frame);

            // Corrupt noise starting with 55 AA followed by real 8-byte frame.
            byte[] stream = new byte[10];
            stream[0] = 0x55;
            stream[1] = 0xAA;
            Buffer.BlockCopy(frame, 0, stream, 2, 8);

            var anomalies = new List<FrameAnomaly>();
            var valid = new List<byte[]>();

            decoder.Feed(stream, nowMs: 10, (in FrameView f) =>
            {
                if (!f.IsValid) anomalies.Add(f.Anomaly);
                else valid.Add(f.ToFrameArray());
            });

            Assert.NotEmpty(anomalies);
            Assert.Single(valid);
            Assert.Equal(frame, valid[0]);
        }

        [Fact]
        public void LengthPrefixed_FourByteLittleEndianLength_WithTimeoutFlush_Works()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = Array.Empty<byte>(),
                LengthFieldOffset = 0,
                LengthFieldSize = 4,
                LengthEndianness = Endianness.Little,
                LengthAdjustment = 4,
                MaxFrameLength = 64,
                InterByteTimeoutMs = 100
            };

            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            byte[] wire = new byte[32];
            int len = encoder.Encode(new byte[] { 0xCA, 0xFE, 0xBA, 0xBE }, wire);

            var events = new List<(FrameAnomaly Anomaly, byte[] Frame)>();
            // Partial 4 bytes at t=10, then gap of 200ms -> PartialFrameTimeout, then full frame at t=210.
            decoder.Feed(wire.AsSpan(0, 4), nowMs: 10, (in FrameView f) => events.Add((f.Anomaly, f.ToFrameArray())));
            Assert.True(decoder.HasPartialFrame);

            decoder.Feed(wire.AsSpan(0, len), nowMs: 210, (in FrameView f) => events.Add((f.Anomaly, f.ToFrameArray())));
            Assert.Equal(2, events.Count);
            Assert.Equal(FrameAnomaly.PartialFrameTimeout, events[0].Anomaly);
            Assert.Equal(FrameAnomaly.None, events[1].Anomaly);
            Assert.Equal(new byte[] { 0xCA, 0xFE, 0xBA, 0xBE }, events[1].Frame.AsSpan(4).ToArray());
        }
    }
}
