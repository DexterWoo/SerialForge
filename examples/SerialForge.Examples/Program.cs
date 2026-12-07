using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using SerialForge.Core.Session;
using SerialForge.Core.Transport;
using SerialForge.Diagnostics;
using SerialForge.Tcp;

namespace SerialForge.Examples
{
    public static class Program
    {
        public static async Task Main()
        {
            await RunLengthPrefixedMcuDemoAsync();
            await RunAsymmetricSpectrometerDemoAsync();
            await RunTcpCobsTelemetryDemoAsync();
            await RunAsciiAtCommandDemoAsync();

            Console.WriteLine();
            Console.WriteLine("ALL 4 SERIALFORGE v0.5.0 EXAMPLES COMPLETED SUCCESSFULLY.");
        }

        private static async Task RunLengthPrefixedMcuDemoAsync()
        {
            var framing = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3, // [AA 55][Len] + Len bytes of [Cmd, Seq, Payload..., CRC16]
                MaxFrameLength = 256,
                Checksum = ChecksumSpec.Crc16Modbus(startOffset: 2, targetOffset: -2)
            };

            var encoder = new LengthPrefixedFrameEncoder(framing);
            using var decoder = new LengthPrefixedFrameDecoder(framing);
            using var loopback = new LoopbackTransport(tx =>
            {
                byte cmd = tx.Span[3];
                byte seq = tx.Span[4];
                if (cmd != 0x10) return null;

                byte[] reply = new byte[17];
                var w = new FrameWriter(reply);
                w.WriteByte(0xAA);
                w.WriteByte(0x55);
                w.WriteByte(14); // 1(cmd) + 1(seq) + 10(payload) + 2(crc16)
                w.WriteByte(0x10);
                w.WriteByte(seq);
                w.WriteSingleLE(24.75f);
                w.WriteSingleLE(101.325f);
                w.WriteUInt16LE(1); // healthy
                w.WriteChecksum(ChecksumAlgorithm.Crc16Modbus, startOffset: 2, length: 13, Endianness.Little);
                return reply;
            }, rxChunkSize: 3);

            using var session = new ProtocolSession(
                loopback,
                decoder,
                encoder,
                FrameMatchers.ByCommandAndSequence(commandOffset: 3, sequenceOffset: 4));

            byte[] reqPayload = { 0x10, 0x07 };
            var (tempC, pressureKpa, status) = await session.RequestAsync(
                reqPayload,
                FrameMatchKey.FromCommandAndSequence(0x10, 0x07),
                (in FrameView f) =>
                {
                    var r = f.CreateReader();
                    r.Skip(5); // AA 55 Len Cmd Seq
                    return (r.ReadSingleLE(), r.ReadSingleLE(), r.ReadUInt16LE());
                });

            Console.WriteLine($"[Demo 1: LengthPrefixed+CRC16] Temp={tempC:F2}C Pressure={pressureKpa:F3}kPa Status={status}");
        }

        private static async Task RunAsymmetricSpectrometerDemoAsync()
        {
            var policy = new NibbleMaskEscapePolicy(startByte: 0xF0, endByte: 0xFA, escapePrefix: 0xF5, tokenHighNibble: 0x50);
            using var decoder = new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
                policy,
                new DelimitedEscapeOptions { IncludeDelimiters = true, MinFrameLength = 5 });

            int statusPollCount = 0;
            using var loopback = new LoopbackTransport(tx =>
            {
                byte seq = tx.Span[1];
                byte cmd = tx.Span[2];

                if (cmd == 0x51 && tx.Length == 262)
                {
                    byte hdrSum = ChecksumAlgorithms.ComputeSum8(tx.Span.Slice(1, 3));
                    byte fullSum = ChecksumAlgorithms.ComputeSum8(tx.Span.Slice(1, 260));
                    byte ack = (tx.Span[4] == hdrSum && tx.Span[261] == fullSum) ? (byte)0x31 : (byte)0x30;
                    return new byte[] { 0xF0, 0x05, 0x51, seq, ack, 0xFA };
                }

                if (cmd == 0x30)
                {
                    statusPollCount++;
                    byte state = statusPollCount < 2 ? (byte)0xB7 : (byte)0xBF;
                    byte sub = statusPollCount < 2 ? (byte)0x00 : (byte)0x01;
                    return new byte[] { 0xF0, 0x06, 0x30, seq, state, sub, 0xFA };
                }

                return null;
            }, rxChunkSize: 4);

            using var session = new ProtocolSession(
                loopback,
                decoder,
                matcher: FrameMatchers.ByCommandAndSequence(commandOffset: 2, sequenceOffset: 3),
                options: new SessionOptions { MinInterCommandDelayMs = 5, HalfDuplex = true });

            byte[] sector = new byte[256];
            sector[0] = 0xAA;
            sector[255] = 0xF0;

            bool flashed = await session.RequestRawAsync(
                frameLength: 262,
                state: (Seq: (byte)3, Data: sector),
                encodeFrame: static (in (byte Seq, byte[] Data) s, Span<byte> frame) =>
                {
                    var w = new FrameWriter(frame);
                    w.WriteByte(0x55);
                    w.WriteByte(s.Seq);
                    w.WriteByte(0x51);
                    w.WriteByte(0x5A);
                    w.WriteChecksum(ChecksumAlgorithm.Sum8, 1, 3);
                    w.WriteBytes(s.Data);
                    w.WriteChecksum(ChecksumAlgorithm.Sum8, 1, 260);
                },
                expectedKey: FrameMatchKey.FromCommandAndSequence(0x51, 3),
                decodeResponse: static (in FrameView f) => f.Frame[4] == 0x31);

            var outcome = await session
                .TriggerRaw(26, (byte)4, static (in byte seq, Span<byte> frame) =>
                {
                    frame[0] = 0x55;
                    frame[1] = seq;
                    frame[2] = 0x31;
                    frame[25] = ChecksumAlgorithms.ComputeSum8(frame.Slice(1, 24));
                })
                .PollStatus(
                    statusRequestFactory: poll =>
                    {
                        byte pollSeq = (byte)(10 + poll);
                        return (BuildFixed26Command(seq: pollSeq, cmd: 0x30), FrameMatchKey.FromCommandAndSequence(0x30, pollSeq));
                    },
                    decodeStatus: static (in FrameView f) => (State: f.Frame[4], Sub: f.Frame[5]))
                .ConfirmWhen(static s => s.State == 0xBF && (s.Sub & 0x0F) == 1)
                .AbortWhen(static s => s.State == 0x32, static s => s.Sub)
                .ExecuteAsync(pollIntervalMs: 5, maxPollsPerAttempt: 5, maxAttempts: 1);

            Console.WriteLine($"[Demo 2: Asymmetric Spectrometer] Flashed={flashed} TriggerConfirmed={outcome.Succeeded} Polls={outcome.PollsExecuted}");
        }

        private static async Task RunTcpCobsTelemetryDemoAsync()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var serverTask = Task.Run(async () =>
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                using NetworkStream stream = client.GetStream();
                var enc = new CobsFrameEncoder(delimiter: 0x00, appendChecksum: ChecksumAlgorithm.Crc8);

                byte[] wire = new byte[64];
                for (byte seq = 1; seq <= 2; seq++)
                {
                    byte[] payload = { 0x80, seq, 0x00, 0x7B }; // contains 0x00, COBS handles transparently
                    int len = enc.Encode(payload, wire);
                    await stream.WriteAsync(wire, 0, len);
                }
                await Task.Delay(50);
                client.Close();
            });

            var captureText = new StringWriter();
            using var captureWriter = new CaptureLogWriter(captureText);
            using var tcp = new TcpByteTransport("127.0.0.1", port);
            using var tap = new RecordingByteTransport(tcp, captureWriter, ownsInner: true);
            using var decoder = new CobsFrameDecoder(new CobsOptions
            {
                Delimiter = 0x00,
                Checksum = ChecksumSpec.Crc8(startOffset: 0, targetOffset: -1)
            });
            using var session = new ProtocolSession(tap, decoder);

            int received = 0;
            await foreach (FrameLease lease in session.ReadAllUnsolicitedAsync())
            {
                using (lease)
                {
                    received++;
                }
                if (received == 2) break;
            }

            await serverTask;
            Console.WriteLine($"[Demo 3: TCP+COBS+Capture] Received={received} Unsolicited Frames, CaptureLines={captureText.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length}");
        }

        private static async Task RunAsciiAtCommandDemoAsync()
        {
            using var decoder = new DelimiterFrameDecoder(new DelimiterFrameOptions
            {
                EndDelimiter = Encoding.ASCII.GetBytes("\r\n"),
                IncludeDelimiters = false,
                IgnoreEmptyFrames = true
            });
            var encoder = new DelimiterFrameEncoder(null, Encoding.ASCII.GetBytes("\r\n"));

            using var loopback = new LoopbackTransport(tx =>
            {
                string cmd = Encoding.ASCII.GetString(tx.Span).Trim();
                return cmd == "AT+CGMI"
                    ? Encoding.ASCII.GetBytes("\r\nSerialForge-Modem\r\n")
                    : Encoding.ASCII.GetBytes("\r\nOK\r\n");
            }, rxChunkSize: 2);

            using var session = new ProtocolSession(loopback, decoder, encoder, FrameMatchers.SingleFlight());
            string id = await session.RequestAsync(
                Encoding.ASCII.GetBytes("AT+CGMI"),
                FrameMatchKey.SingleFlight,
                static (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame));

            Console.WriteLine($"[Demo 4: ASCII AT] Response='{id}'");
        }

        private static byte[] BuildFixed26Command(byte seq, byte cmd)
        {
            byte[] buf = new byte[26];
            buf[0] = 0x55;
            buf[1] = seq;
            buf[2] = cmd;
            buf[25] = ChecksumAlgorithms.ComputeSum8(buf.AsSpan(1, 24));
            return buf;
        }
    }
}
