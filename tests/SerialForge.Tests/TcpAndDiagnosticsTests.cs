using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using SerialForge.Core.Session;
using SerialForge.Core.Transport;
using SerialForge.Diagnostics;
using SerialForge.SerialPort;
using SerialForge.Tcp;
using Xunit;

namespace SerialForge.Tests
{
    public class TcpAndDiagnosticsTests
    {
        [Fact]
        public async Task TcpByteTransport_FragmentedRequestReplyAndRecordingTap_WorksEndToEnd()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                MaxFrameLength = 128,
                Checksum = ChecksumSpec.Crc16Modbus(2, targetOffset: -2)
            };
            var encoder = new LengthPrefixedFrameEncoder(opts);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;

                var serverTask = Task.Run(async () =>
                {
                    using TcpClient client = await listener.AcceptTcpClientAsync();
                    client.NoDelay = true;
                    using NetworkStream stream = client.GetStream();

                    byte[] rx = new byte[64];
                    int total = 0;
                    while (total < 7)
                    {
                        int n = await stream.ReadAsync(rx, total, rx.Length - total);
                        if (n == 0) return;
                        total += n;
                    }

                    byte[] reply = new byte[9];
                    int replyLen = encoder.Encode(new byte[] { rx[3], rx[4], 0x99 }, reply);
                    // Intentionally split reply over TCP in 2 fragments.
                    await stream.WriteAsync(reply, 0, 3);
                    await stream.FlushAsync();
                    await Task.Delay(15);
                    await stream.WriteAsync(reply, 3, replyLen - 3);
                    await stream.FlushAsync();
                });

                var logText = new StringWriter();
                using var logWriter = new CaptureLogWriter(logText);
                using var tcp = new TcpByteTransport("127.0.0.1", port);
                using var tap = new RecordingByteTransport(tcp, logWriter, ownsInner: true);
                using var decoder = new LengthPrefixedFrameDecoder(opts);
                using var session = new ProtocolSession(
                    tap,
                    decoder,
                    encoder,
                    FrameMatchers.ByCommandAndSequence(3, 4));

                byte result = await session.RequestAsync(
                    new byte[] { 0x12, 0x05 },
                    FrameMatchKey.FromCommandAndSequence(0x12, 0x05),
                    static (in FrameView f) => f.Frame[5]);

                Assert.Equal((byte)0x99, result);
                await serverTask;
                logWriter.Flush();

                var records = CaptureLogReader.ReadAll(new StringReader(logText.ToString()));
                Assert.Contains(records, r => r.Direction == CaptureDirection.Tx);
                Assert.Contains(records, r => r.Direction == CaptureDirection.Rx);

                using var replayDecoder = new LengthPrefixedFrameDecoder(opts);
                var replayed = new List<byte>();
                CaptureLogReader.Replay(records, replayDecoder, (in FrameView f) =>
                {
                    Assert.True(f.IsValid);
                    replayed.Add(f.Frame[5]);
                });
                Assert.Equal(new byte[] { 0x99 }, replayed);
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public void CaptureLogReader_ReplaysSampleJsonlWithTimeoutAndStickyFrames()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "examples")))
            {
                dir = Directory.GetParent(dir)?.FullName;
            }
            Assert.NotNull(dir);

            string samplePath = Path.Combine(dir!, "examples", "captures", "noisy-sticky-frames.jsonl");
            var records = CaptureLogReader.ReadFile(samplePath);
            using var decoder = new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
                new NibbleMaskEscapePolicy(),
                new DelimitedEscapeOptions { IncludeDelimiters = true, InterByteTimeoutMs = 250 });

            var anomalies = new List<FrameAnomaly>();
            CaptureLogReader.Replay(records, decoder, (in FrameView f) => anomalies.Add(f.Anomaly));

            Assert.Equal(
                new[]
                {
                    FrameAnomaly.None,
                    FrameAnomaly.None,
                    FrameAnomaly.PartialFrameTimeout,
                    FrameAnomaly.None
                },
                anomalies);
        }

        [Fact]
        public void SerialPortOptions_ValidationAndTransportConstruction_ChecksArguments()
        {
            var badOpts = new SerialPortOptions { BaudRate = -1 };
            Assert.Throws<ArgumentOutOfRangeException>(() => badOpts.Validate());

            var badStop = new SerialPortOptions { StopBits = StopBits.None };
            Assert.Throws<ArgumentOutOfRangeException>(() => badStop.Validate());

            Assert.Throws<ArgumentException>(() => new SerialPortTransport(""));

            using var port = new SerialPortTransport("COM250", new SerialPortOptions
            {
                BaudRate = 115200,
                Handshake = Handshake.RequestToSend,
                DtrEnable = false,
                RtsEnable = true
            });
            Assert.False(port.IsOpen);
            Assert.Equal("COM250", port.PortName);
        }

        [Fact]
        public async Task StreamByteTransport_MemoryStreamRoundTrip_WorksCleanly()
        {
            using var ms = new MemoryStream(new byte[] { 0xAA, 0x55, 0x04, 0x10, 0x01, 0x2A, 0x3F });
            using var transport = new StreamByteTransport(ms, ownsStream: false);
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                Checksum = ChecksumSpec.Sum8Trailing(2, targetOffset: -1)
            };

            using var decoder = new LengthPrefixedFrameDecoder(opts);
            using var session = new ProtocolSession(transport, decoder);
            using var cts = new CancellationTokenSource(2000);
            using FrameLease lease = await session.ReadUnsolicitedFrameAsync(cts.Token);

            Assert.True(lease.IsValid);
            Assert.Equal((byte)0x2A, lease.FrameSpan[5]);
        }

        [Fact]
        public void FrameReportWriter_FormatsValidAndAnomalousFramesAsValidJson()
        {
            var validView = new FrameView(new byte[] { 0xF0, 0xF5, 0x50, 0xFA }, new byte[] { 0xF0, 0xF0, 0xFA }, escapeCount: 1);
            string validJson = FrameReportWriter.FormatJson(in validView);
            using (var doc = System.Text.Json.JsonDocument.Parse(validJson))
            {
                Assert.True(doc.RootElement.GetProperty("isValid").GetBoolean());
                Assert.Equal(1, doc.RootElement.GetProperty("escapeCount").GetInt32());
                Assert.Equal("F0-F0-FA", doc.RootElement.GetProperty("frameHex").GetString());
                Assert.Equal("F0-F5-50-FA", doc.RootElement.GetProperty("rawWireHex").GetString());
            }

            var badView = new FrameView(new byte[] { 0xF0, 0xF5, 0x99 }, FrameAnomaly.InvalidEscapeToken, anomalyDetail: 0x99);
            string badJson = FrameReportWriter.FormatJson(in badView);
            using (var doc = System.Text.Json.JsonDocument.Parse(badJson))
            {
                Assert.False(doc.RootElement.GetProperty("isValid").GetBoolean());
                Assert.Equal("InvalidEscapeToken", doc.RootElement.GetProperty("anomaly").GetString());
                Assert.Equal("99", doc.RootElement.GetProperty("anomalyDetailHex").GetString());
            }
        }

        [Fact]
        public async Task SerialPortPty_EndToEndOverVirtualPtyPair_WhenConfigured()
        {
            string? ptyA = Environment.GetEnvironmentVariable("SERIALFORGE_PTY_A");
            string? ptyB = Environment.GetEnvironmentVariable("SERIALFORGE_PTY_B");
            if (string.IsNullOrWhiteSpace(ptyA) || string.IsNullOrWhiteSpace(ptyB))
            {
                // Run only when virtual PTY pair (e.g. Linux socat CI job) is provided.
                return;
            }

            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                Checksum = ChecksumSpec.Crc16Modbus(2, targetOffset: -2)
            };

            var enc = new LengthPrefixedFrameEncoder(opts);
            using var decA = new LengthPrefixedFrameDecoder(opts);
            using var decB = new LengthPrefixedFrameDecoder(opts);

            using var portA = new SerialPortTransport(ptyA!, new SerialPortOptions { BaudRate = 115200 });
            using var portB = new SerialPortTransport(ptyB!, new SerialPortOptions { BaudRate = 115200 });
            using var sessionA = new ProtocolSession(portA, decA, enc, FrameMatchers.ByCommandAndSequence(3, 4));
            using var sessionB = new ProtocolSession(portB, decB, enc);

            await sessionA.StartAsync();
            await sessionB.StartAsync();

            using var cts = new CancellationTokenSource(3000);
            var responderTask = Task.Run(async () =>
            {
                using FrameLease req = await sessionB.ReadUnsolicitedFrameAsync(cts.Token);
                byte cmd = req.FrameSpan[3];
                byte seq = req.FrameSpan[4];
                byte val = req.FrameSpan[5];
                await sessionB.SendAsync(new byte[] { cmd, seq, (byte)(val + 1) }, cts.Token);
            }, cts.Token);

            byte echoed = await sessionA.RequestAsync(
                new byte[] { 0x22, 0x09, 0x41 },
                FrameMatchKey.FromCommandAndSequence(0x22, 0x09),
                static (in FrameView f) => f.Frame[5],
                timeoutMs: 3000,
                cancellationToken: cts.Token);

            await responderTask;
            Assert.Equal((byte)0x42, echoed);
        }
    }
}
