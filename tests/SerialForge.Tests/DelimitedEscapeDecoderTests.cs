using System;
using System.Collections.Generic;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using Xunit;

namespace SerialForge.Tests
{
    public class DelimitedEscapeDecoderTests
    {
        [Fact]
        public void NibbleMask_EscapedLengthByteAndStickyFrames_DecodesCleanly()
        {
            using var decoder = new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
                new NibbleMaskEscapePolicy(0xF0, 0xFA, 0xF5, 0x50),
                new DelimitedEscapeOptions { IncludeDelimiters = true, MinFrameLength = 5 });

            byte[] wire = HexCodec.FromHex("FF-00-F0-F5-50-30-02-B7-31-FA-F0-06-30-03-BF-F5-55-FA");
            var frames = new List<(byte[] Unescaped, int Escapes, FrameAnomaly Anomaly)>();

            // Feed 1 byte at a time to stress state transitions.
            for (int i = 0; i < wire.Length; i++)
            {
                decoder.Feed(wire.AsSpan(i, 1), nowMs: 100, (in FrameView f) =>
                {
                    frames.Add((f.ToFrameArray(), f.EscapeCount, f.Anomaly));
                });
            }

            Assert.Equal(2, frames.Count);
            Assert.Equal(FrameAnomaly.None, frames[0].Anomaly);
            Assert.Equal(1, frames[0].Escapes);
            Assert.Equal(HexCodec.FromHex("F0-F0-30-02-B7-31-FA"), frames[0].Unescaped);

            Assert.Equal(FrameAnomaly.None, frames[1].Anomaly);
            Assert.Equal(1, frames[1].Escapes);
            Assert.Equal(HexCodec.FromHex("F0-06-30-03-BF-F5-FA"), frames[1].Unescaped);
        }

        [Fact]
        public void Hdlc_SingleSharedFlagBackToBackFrames_DecodesAllWithoutPhaseInversion()
        {
            using var decoder = new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
                new HdlcXorEscapePolicy(),
                new DelimitedEscapeOptions { IncludeDelimiters = false, AllowSingleSharedDelimiter = true });

            // 7E [11 7D 5E] 7E [22 7D 5D] 7E [33] 7E — single shared 0x7E flag between adjacent frames!
            byte[] wire = HexCodec.FromHex("7E-11-7D-5E-7E-22-7D-5D-7E-33-7E");
            var decoded = new List<byte[]>();

            decoder.Feed(wire, nowMs: 100, (in FrameView f) =>
            {
                Assert.True(f.IsValid);
                decoded.Add(f.ToFrameArray());
            });

            Assert.Equal(3, decoded.Count);
            Assert.Equal(new byte[] { 0x11, 0x7E }, decoded[0]);
            Assert.Equal(new byte[] { 0x22, 0x7D }, decoded[1]);
            Assert.Equal(new byte[] { 0x33 }, decoded[2]);
            Assert.False(decoder.HasPartialFrame);
        }

        [Fact]
        public void Hdlc_SingleFrameFollowedBySilence_ProducesZeroSpuriousTimeouts()
        {
            using var decoder = new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
                new HdlcXorEscapePolicy(),
                new DelimitedEscapeOptions { IncludeDelimiters = false, InterByteTimeoutMs = 200 });

            byte[] wire = HexCodec.FromHex("7E-11-22-7E");
            var events = new List<FrameAnomaly>();

            decoder.Feed(wire, nowMs: 100, (in FrameView f) => events.Add(f.Anomaly));
            bool flushed = decoder.TryFlushTimeout(nowMs: 500, (in FrameView f) => events.Add(f.Anomaly));
            Assert.False(flushed);

            // Random line noise arriving after idle decay must be ignored, not framed.
            decoder.Feed(new byte[] { 0xAA, 0xBB }, nowMs: 505, (in FrameView f) => events.Add(f.Anomaly));

            Assert.Single(events);
            Assert.Equal(FrameAnomaly.None, events[0]);
        }

        [Fact]
        public void Hdlc_DoubleFlagBackToBack_DecodesBothCleanly()
        {
            using var decoder = new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
                new HdlcXorEscapePolicy(),
                new DelimitedEscapeOptions { IncludeDelimiters = false });

            byte[] wire = HexCodec.FromHex("7E-11-7E-7E-22-7E");
            var decoded = new List<byte[]>();
            decoder.Feed(wire, nowMs: 50, (in FrameView f) =>
            {
                Assert.True(f.IsValid);
                decoded.Add(f.ToFrameArray());
            });

            Assert.Equal(2, decoded.Count);
            Assert.Equal(new byte[] { 0x11 }, decoded[0]);
            Assert.Equal(new byte[] { 0x22 }, decoded[1]);
        }

        [Fact]
        public void Hdlc_AbortSequence7D7E_EmitsDanglingEscapeAndRecoversNextFrame()
        {
            using var decoder = new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
                new HdlcXorEscapePolicy(),
                new DelimitedEscapeOptions { IncludeDelimiters = false });

            // First frame aborted with 7D 7E, followed immediately by valid frame 22 33 7E.
            byte[] wire = HexCodec.FromHex("7E-11-7D-7E-22-33-7E");
            var results = new List<(FrameAnomaly Anomaly, byte[] Frame)>();

            decoder.Feed(wire, nowMs: 10, (in FrameView f) => results.Add((f.Anomaly, f.ToFrameArray())));

            Assert.Equal(2, results.Count);
            Assert.Equal(FrameAnomaly.DanglingEscapeBeforeDelimiter, results[0].Anomaly);
            Assert.Equal(FrameAnomaly.None, results[1].Anomaly);
            Assert.Equal(new byte[] { 0x22, 0x33 }, results[1].Frame);
        }

        [Fact]
        public void Hdlc_MidFrameCablePullAndTimeout_PreventsFlagPhaseInversion()
        {
            using var decoder = new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
                new HdlcXorEscapePolicy(),
                new DelimitedEscapeOptions { IncludeDelimiters = true, InterByteTimeoutMs = 200 });

            var anomalies = new List<FrameAnomaly>();
            var valid = new List<byte[]>();

            decoder.Feed(HexCodec.FromHex("7E-AA-BB"), nowMs: 100, (in FrameView _) => { });
            Assert.True(decoder.HasPartialFrame);

            decoder.Feed(HexCodec.FromHex("7E-11-7D-5E-22-7E"), nowMs: 450, (in FrameView f) =>
            {
                if (!f.IsValid) anomalies.Add(f.Anomaly);
                else valid.Add(f.ToFrameArray());
            });

            Assert.Single(anomalies);
            Assert.Equal(FrameAnomaly.PartialFrameTimeout, anomalies[0]);
            Assert.Single(valid);
            Assert.Equal(new byte[] { 0x7E, 0x11, 0x7E, 0x22, 0x7E }, valid[0]);
        }

        [Fact]
        public void Slip_EncoderAndDecoder_RoundTripWithSingleSharedEndFlag()
        {
            var encoder = new DelimitedEscapeFrameEncoder<SlipEscapePolicy>(new SlipEscapePolicy(), ChecksumAlgorithm.Crc8);
            using var decoder = new DelimitedEscapeFrameDecoder<SlipEscapePolicy>(
                new SlipEscapePolicy(),
                new DelimitedEscapeOptions
                {
                    IncludeDelimiters = false,
                    Checksum = ChecksumSpec.Crc8(0, targetOffset: -1)
                });

            byte[] p1 = { 0x01, 0xC0, 0xDB, 0x02 };
            byte[] p2 = { 0xC0, 0xDB, 0x99 };
            byte[] buf = new byte[64];

            int n1 = encoder.Encode(p1, buf);
            int n2 = encoder.Encode(p2, buf.AsSpan(n1));

            // Remove one middle 0xC0 to test shared single END between p1 and p2 as well.
            byte[] combined = new byte[n1 + n2 - 1];
            Buffer.BlockCopy(buf, 0, combined, 0, n1);
            Buffer.BlockCopy(buf, n1 + 1, combined, n1, n2 - 1);

            var frames = new List<byte[]>();
            for (int i = 0; i < combined.Length; i++)
            {
                decoder.Feed(combined.AsSpan(i, 1), nowMs: 10, (in FrameView f) =>
                {
                    Assert.True(f.IsValid);
                    frames.Add(f.Frame.Slice(0, f.Frame.Length - 1).ToArray());
                });
            }

            Assert.Equal(2, frames.Count);
            Assert.Equal(p1, frames[0]);
            Assert.Equal(p2, frames[1]);
        }

        [Fact]
        public void DelimitedDecoder_OverflowAndBadEscapeToken_EmitsDiagnosticAnomalies()
        {
            using var decoder = new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
                new NibbleMaskEscapePolicy(),
                new DelimitedEscapeOptions { MaxFrameBytes = 16, IncludeDelimiters = true });

            var anomalies = new List<(FrameAnomaly Anomaly, byte Detail)>();
            byte[] runaway = new byte[24];
            runaway[0] = 0xF0;
            for (int i = 1; i < runaway.Length; i++) runaway[i] = 0x41;

            decoder.Feed(runaway, nowMs: 10, (in FrameView f) => anomalies.Add((f.Anomaly, f.AnomalyDetail)));
            Assert.Single(anomalies);
            Assert.Equal(FrameAnomaly.FrameOverflow, anomalies[0].Anomaly);
            Assert.False(decoder.HasPartialFrame);

            anomalies.Clear();
            decoder.Feed(HexCodec.FromHex("F0-06-30-04-F5-99-FA"), nowMs: 20, (in FrameView f) => anomalies.Add((f.Anomaly, f.AnomalyDetail)));
            Assert.Single(anomalies);
            Assert.Equal(FrameAnomaly.InvalidEscapeToken, anomalies[0].Anomaly);
            Assert.Equal((byte)0x99, anomalies[0].Detail);
        }
    }
}
