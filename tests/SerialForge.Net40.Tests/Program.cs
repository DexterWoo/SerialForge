using System;
using System.Collections.Generic;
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
using SerialForge.Core.Time;
using SerialForge.Core.Transport;
using SerialForge.Diagnostics;
using SerialForge.SerialPort;
using SerialForge.Tcp;

namespace SerialForge.Net40.Tests
{
    public static class Program
    {
        private static int s_passed;

        public static int Main()
        {
            Run("ChecksumsAndBinaryPrimitives", TestChecksumsAndBinaryPrimitives);
            Run("FramingCatalogAndEscapePolicies", TestFramingCatalogAndEscapePolicies);
            Run("ProtocolSessionSyncAndTaskAsync", TestProtocolSessionSyncAndTaskAsync);
            Run("HalfDuplexMinSpacingAndStaleFrameProtection", TestHalfDuplexMinSpacingAndStaleFrameProtection);
            Run("PolledTransactionConfirmAndFaultAbort", TestPolledTransactionConfirmAndFaultAbort);
            Run("UnsolicitedQueueAndCallbackSafety", TestUnsolicitedQueueAndCallbackSafety);
            Run("ConcurrentFlushStaleRxPreservesOrder", TestConcurrentFlushStaleRxPreservesOrder);
            Run("TcpRecordingAndJsonlReplay", TestTcpRecordingAndJsonlReplay);
            Run("SerialPortOptionsAndValidation", TestSerialPortOptionsAndValidation);
            Run("PredicateRequestUntilAndFrameReceived", TestPredicateRequestUntilAndFrameReceived);
            Run("MigrationHintsMetadata", TestMigrationHintsMetadata);

            Console.WriteLine($"ALL {s_passed} NET40 RUNTIME TESTS PASSED.");
            return 0;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                s_passed++;
                Console.WriteLine($"  [PASS] {name}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  [FAIL] {name}: {ex.GetType().FullName}: {ex.Message}");
                Console.Error.WriteLine(ex.StackTrace);
                throw;
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException("Assertion failed: " + message);
        }

        private static void TestChecksumsAndBinaryPrimitives()
        {
            byte[] vector = Encoding.ASCII.GetBytes("123456789");
            Assert(ChecksumAlgorithms.ComputeCrc16Modbus(vector) == 0x4B37, "CRC16-Modbus mismatch");
            Assert(ChecksumAlgorithms.ComputeCrc16CcittFalse(vector) == 0x29B1, "CRC16-CCITT-FALSE mismatch");
            Assert(ChecksumAlgorithms.ComputeCrc16Xmodem(vector) == 0x31C3, "CRC16-XMODEM mismatch");
            Assert(ChecksumAlgorithms.ComputeCrc16Kermit(vector) == 0x2189, "CRC16-KERMIT mismatch");
            Assert(ChecksumAlgorithms.ComputeCrc32(vector) == 0xCBF43926u, "CRC32 mismatch");
            Assert(ChecksumAlgorithms.ComputeCrc8(vector) == 0xF4, "CRC8 mismatch");
            Assert(ChecksumAlgorithms.ComputeCrc8Maxim(vector) == 0xA1, "CRC8-Maxim mismatch");

            byte[] buf = new byte[32];
            var w = new FrameWriter(buf, Endianness.Little);
            w.WriteUInt16(0x1234);
            w.WriteInt32BE(-12345678);
            w.WriteSingleLE(24.75f);
            w.WriteDoubleBE(101.325);
            w.WriteAsciiFixed("XP40", 6, 0);

            var r = new FrameReader(new ReadOnlyByteSlice(buf, 0, w.Position), Endianness.Little);
            Assert(r.ReadUInt16() == 0x1234, "UInt16 mismatch");
            Assert(r.ReadInt32BE() == -12345678, "Int32BE mismatch");
            Assert(Math.Abs(r.ReadSingleLE() - 24.75f) < 0.0001f, "SingleLE mismatch");
            Assert(Math.Abs(r.ReadDoubleBE() - 101.325) < 0.00001, "DoubleBE mismatch");
            Assert(r.ReadAsciiZ(6) == "XP40", "AsciiZ mismatch");

            byte[] parsed = HexCodec.FromHex("AA-55 0x01:FF");
            Assert(HexCodec.ToHex(parsed) == "AA-55-01-FF", "HexCodec round-trip mismatch");
        }

        private static void TestFramingCatalogAndEscapePolicies()
        {
            // 1. LengthPrefixed + CRC16-Modbus + Trailer + false sync resync
            var lpOpts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                Trailer = new byte[] { 0x0D, 0x0A },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 5, // [AA 55 Len] + [Payload + CRC16] + [0D 0A]
                MaxFrameLength = 64,
                Checksum = ChecksumSpec.Crc16Modbus(startOffset: 2, targetOffset: -4)
            };
            var lpEnc = new LengthPrefixedFrameEncoder(lpOpts);
            using var lpDec = new LengthPrefixedFrameDecoder(lpOpts);
            byte[] payload = new byte[] { 0x10, 0x07, 0x42 };
            byte[] wire = new byte[lpEnc.GetMaxEncodedLength(payload.Length)];
            int wireLen = lpEnc.Encode(payload, wire);

            byte[] noisy = new byte[4 + wireLen];
            noisy[0] = 0xAA; noisy[1] = 0x55; noisy[2] = 0xFF; noisy[3] = 0x99; // false sync header
            Buffer.BlockCopy(wire, 0, noisy, 4, wireLen);

            int validLp = 0;
            for (int i = 0; i < noisy.Length; i++)
            {
                lpDec.Feed(new ReadOnlyByteSlice(noisy, i, 1), i, (in FrameView f) =>
                {
                    if (f.IsValid) validLp++;
                });
            }
            Assert(validLp == 1, $"Expected 1 LengthPrefixed frame, got {validLp}");

            // 2. C13-style NibbleMask (F0..FA, F5 escape)
            var nibblePolicy = new NibbleMaskEscapePolicy(0xF0, 0xFA, 0xF5);
            var nibbleEnc = new DelimitedEscapeFrameEncoder<NibbleMaskEscapePolicy>(nibblePolicy);
            using var nibbleDec = new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
                nibblePolicy,
                new DelimitedEscapeOptions { IncludeDelimiters = true });
            byte[] nibblePayload = new byte[] { 0x06, 0x30, 0xF0, 0xF5, 0xFA };
            byte[] nibbleWire = new byte[nibbleEnc.GetMaxEncodedLength(nibblePayload.Length)];
            int nwLen = nibbleEnc.Encode(nibblePayload, nibbleWire);
            byte[]? decodedNibble = null;
            int escapeCount = 0;
            nibbleDec.Feed(new ReadOnlyByteSlice(nibbleWire, 0, nwLen), 10, (in FrameView f) =>
            {
                Assert(f.IsValid, "Nibble frame invalid");
                decodedNibble = f.ToFrameArray();
                escapeCount = f.EscapeCount;
            });
            Assert(decodedNibble != null && escapeCount == 3 && decodedNibble[0] == 0xF0 && decodedNibble[decodedNibble.Length - 1] == 0xFA,
                "NibbleMask decode mismatch");

            // 3. HDLC shared-flag back-to-back
            var hdlcPolicy = new HdlcXorEscapePolicy();
            using var hdlcDec = new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
                hdlcPolicy,
                new DelimitedEscapeOptions { IncludeDelimiters = false });
            byte[] hdlcStream = new byte[] { 0x7E, 0x01, 0x7D, 0x5E, 0x7E, 0x02, 0x03, 0x7E };
            var hdlcFrames = new List<byte[]>();
            hdlcDec.Feed(hdlcStream, 0, (in FrameView f) =>
            {
                if (f.IsValid) hdlcFrames.Add(f.ToFrameArray());
            });
            Assert(hdlcFrames.Count == 2 && hdlcFrames[0][1] == 0x7E && hdlcFrames[1][0] == 0x02, "HDLC back-to-back mismatch");

            // 4. Delimiter with IgnoreEmptyFrames (AT modem)
            using var atDec = new DelimiterFrameDecoder(new DelimiterFrameOptions
            {
                EndDelimiter = new byte[] { (byte)'\r', (byte)'\n' },
                IgnoreEmptyFrames = true
            });
            var atLines = new List<string>();
            atDec.Feed(Encoding.ASCII.GetBytes("\r\nOK\r\n\r\nREADY\r\n"), 0, (in FrameView f) =>
            {
                if (f.IsValid) atLines.Add(BinarySpanPrimitives.ReadAscii(f.Frame));
            });
            Assert(atLines.Count == 2 && atLines[0] == "OK" && atLines[1] == "READY", "AT delimiter mismatch");

            // 5. COBS (>254 bytes)
            var cobsEnc = new CobsFrameEncoder(0x00, ChecksumAlgorithm.Crc16Modbus);
            using var cobsDec = new CobsFrameDecoder(new CobsOptions
            {
                MaxFrameBytes = 512,
                Checksum = ChecksumSpec.Crc16Modbus(0, targetOffset: -2)
            });
            byte[] bigPayload = new byte[270];
            for (int i = 0; i < bigPayload.Length; i++) bigPayload[i] = (byte)(i % 13 == 0 ? 0 : (i % 251) + 1);
            byte[] cobsWire = new byte[cobsEnc.GetMaxEncodedLength(bigPayload.Length)];
            int cwLen = cobsEnc.Encode(bigPayload, cobsWire);
            bool cobsOk = false;
            cobsDec.Feed(new ReadOnlyByteSlice(cobsWire, 0, cwLen), 0, (in FrameView f) =>
            {
                cobsOk = f.IsValid && f.Frame.Length == bigPayload.Length + 2;
            });
            Assert(cobsOk, "COBS round-trip failed");
        }

        private static void TestProtocolSessionSyncAndTaskAsync()
        {
            var lpOpts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                Checksum = ChecksumSpec.Crc16Modbus(startOffset: 2, targetOffset: -2)
            };
            var enc = new LengthPrefixedFrameEncoder(lpOpts);
            using var transport = new LoopbackTransport();
            transport.OnTransmit = tx =>
            {
                // Echo back [Cmd][Seq][Value=Seq*2]
                byte cmd = tx[3];
                byte seq = tx[4];
                byte[] replyPayload = new byte[] { cmd, seq, (byte)(seq * 2) };
                byte[] replyWire = new byte[enc.GetMaxEncodedLength(replyPayload.Length)];
                int len = enc.Encode(replyPayload, replyWire);
                byte[] exact = new byte[len];
                Buffer.BlockCopy(replyWire, 0, exact, 0, len);
                transport.EnqueueIncomingChunked(exact, maxChunkSize: 2);
            };

            using var session = new ProtocolSession(
                transport,
                new LengthPrefixedFrameDecoder(lpOpts),
                enc,
                FrameMatchers.ByCommandAndSequence(commandOffset: 3, sequenceOffset: 4));

            // Synchronous request (C13App-style, zero async/await)
            byte valSync = session.Request(
                new byte[] { 0x10, 0x05 },
                FrameMatchKey.FromCommandAndSequence(0x10, 0x05),
                (ref FrameReader r) =>
                {
                    r.Skip(5);
                    return r.ReadByte();
                },
                timeoutMs: 1000);
            Assert(valSync == 10, $"Expected 10, got {valSync}");

            // Pure .NET 4.0 Task<T> async request (zero Microsoft.Bcl.Async)
            Task<byte> task = session.RequestAsync(
                new byte[] { 0x10, 0x09 },
                FrameMatchKey.FromCommandAndSequence(0x10, 0x09),
                (in FrameView f) => f.Frame[5],
                timeoutMs: 1000);
            Assert(task.Wait(2000) && task.Result == 18, "Task<T> RequestAsync failed");
        }

        private static void TestHalfDuplexMinSpacingAndStaleFrameProtection()
        {
            var opts = new DelimiterFrameOptions { EndDelimiter = new byte[] { (byte)'\n' } };
            var enc = new DelimiterFrameEncoder(null, opts.EndDelimiter);
            using var transport = new LoopbackTransport();
            int sendCount = 0;

            transport.OnTransmit = tx =>
            {
                int n = Interlocked.Increment(ref sendCount);
                if (n == 1)
                {
                    transport.EnqueueIncoming(Encoding.ASCII.GetBytes("R1\n"));
                }
                else if (n == 2)
                {
                    transport.EnqueueIncoming(Encoding.ASCII.GetBytes("R2\n"));
                }
            };

            using var session = new ProtocolSession(
                transport,
                new DelimiterFrameDecoder(opts),
                enc,
                FrameMatchers.SingleFlight(),
                new SessionOptions
                {
                    HalfDuplex = true,
                    MinInterCommandDelayMs = 80,
                    DefaultTimeoutMs = 1000
                });

            string r1 = session.Request(
                Encoding.ASCII.GetBytes("Q1"),
                FrameMatchKey.SingleFlight,
                (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame));
            Assert(r1 == "R1", "Expected R1");

            // Inject a stale late frame during the MinInterCommandDelayMs window BEFORE Q2 is sent.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(20);
                transport.EnqueueIncoming(Encoding.ASCII.GetBytes("STALE\n"));
            });

            long t0 = MonotonicClock.GetTimestampMs();
            string r2 = session.Request(
                Encoding.ASCII.GetBytes("Q2"),
                FrameMatchKey.SingleFlight,
                (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame));
            long elapsed = MonotonicClock.GetTimestampMs() - t0;

            Assert(r2 == "R2", $"Stale frame hijacked Q2! Got '{r2}'");
            Assert(elapsed >= 60, $"MinInterCommandDelayMs not respected (elapsed {elapsed}ms)");
        }

        private static void TestPolledTransactionConfirmAndFaultAbort()
        {
            var opts = new DelimiterFrameOptions { EndDelimiter = new byte[] { (byte)'\n' } };
            var enc = new DelimiterFrameEncoder(null, opts.EndDelimiter);
            using var transport = new LoopbackTransport();
            int pollCount = 0;
            bool triggerFault = false;

            transport.OnTransmit = tx =>
            {
                string line = Encoding.ASCII.GetString(tx, 0, tx.Length - 1);
                if (line.StartsWith("POLL:", StringComparison.Ordinal))
                {
                    int p = Interlocked.Increment(ref pollCount);
                    string seq = line.Substring(5);
                    string state = triggerFault ? "FAULT:42" : (p >= 2 ? "DONE:0" : "BUSY:0");
                    transport.EnqueueIncoming(Encoding.ASCII.GetBytes(seq + ":" + state + "\n"));
                }
            };

            using var session = new ProtocolSession(
                transport,
                new DelimiterFrameDecoder(opts),
                enc,
                FrameMatchers.ByByte(0));

            var ok = session
                .Trigger(Encoding.ASCII.GetBytes("START"))
                .PollStatus(
                    poll => new StatusPollRequest(
                        Encoding.ASCII.GetBytes("POLL:" + (char)('A' + poll)),
                        FrameMatchKey.FromByte((byte)('A' + poll))),
                    (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame))
                .ConfirmWhen(s => s.IndexOf("DONE", StringComparison.Ordinal) >= 0)
                .AbortWhen(s => s.IndexOf("FAULT", StringComparison.Ordinal) >= 0, _ => 42)
                .Execute(pollIntervalMs: 10, maxPollsPerAttempt: 5, maxAttempts: 1);

            Assert(ok.Succeeded && !ok.AbortedByFault && ok.TotalPolls == 2, "PolledTransaction confirm failed");

            triggerFault = true;
            var fault = session
                .Trigger(Encoding.ASCII.GetBytes("START"))
                .PollStatus(
                    poll => new StatusPollRequest(
                        Encoding.ASCII.GetBytes("POLL:" + (char)('M' + poll)),
                        FrameMatchKey.FromByte((byte)('M' + poll))),
                    (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame))
                .ConfirmWhen(s => s.IndexOf("DONE", StringComparison.Ordinal) >= 0)
                .AbortWhen(s => s.IndexOf("FAULT", StringComparison.Ordinal) >= 0, _ => 42)
                .Execute(pollIntervalMs: 10, maxPollsPerAttempt: 5, maxAttempts: 3);

            Assert(!fault.Succeeded && fault.AbortedByFault && fault.FaultCode == 42 && fault.AttemptsUsed == 1,
                "PolledTransaction fault short-circuit failed");
        }

        private static void TestUnsolicitedQueueAndCallbackSafety()
        {
            var opts = new DelimiterFrameOptions { EndDelimiter = new byte[] { (byte)'\n' } };
            using var transport = new LoopbackTransport();
            int callbackErrors = 0;
            bool disposeInsideCallbackDone = false;

            using (var session = new ProtocolSession(
                transport,
                new DelimiterFrameDecoder(opts),
                null,
                FrameMatchers.SingleFlight(),
                new SessionOptions { UnsolicitedQueueCapacity = 2 }))
            {
                session.CallbackException += _ => Interlocked.Increment(ref callbackErrors);
                session.UnsolicitedFrameReceived += (in FrameView f) =>
                {
                    string s = BinarySpanPrimitives.ReadAscii(f.Frame);
                    if (s == "THROW") throw new InvalidOperationException("Boom");
                };

                transport.EnqueueIncoming(Encoding.ASCII.GetBytes("THROW\nM1\nM2\nM3\n"));
                Thread.Sleep(80);

                Assert(callbackErrors == 1, $"Expected 1 CallbackException, got {callbackErrors}");
                Assert(session.Metrics.UnsolicitedDropped >= 2, "Drop-oldest eviction did not trigger");

                Assert(session.TryReadUnsolicited(out FrameLease? l1, 500) && l1 != null, "Expected M2");
                using (l1!) Assert(BinarySpanPrimitives.ReadAscii(l1!.FrameSpan) == "M2", "Expected M2");
                Assert(session.TryReadUnsolicited(out FrameLease? l2, 500) && l2 != null, "Expected M3");
                using (l2!) Assert(BinarySpanPrimitives.ReadAscii(l2!.FrameSpan) == "M3", "Expected M3");
            }

            // Dispose called synchronously inside UnsolicitedFrameReceived must not deadlock.
            using var transport2 = new LoopbackTransport();
            var session2 = new ProtocolSession(transport2, new DelimiterFrameDecoder(opts));
            var done = new ManualResetEventSlim(false);
            session2.UnsolicitedFrameReceived += (in FrameView _) =>
            {
                session2.Dispose();
                disposeInsideCallbackDone = true;
                done.Set();
            };
            transport2.EnqueueIncoming(Encoding.ASCII.GetBytes("DIE\n"));
            Assert(done.Wait(2000) && disposeInsideCallbackDone, "Callback-initiated Dispose deadlocked");
        }

        private static void TestConcurrentFlushStaleRxPreservesOrder()
        {
            var opts = new DelimiterFrameOptions { EndDelimiter = new byte[] { (byte)'\n' }, InterByteTimeoutMs = 5000 };
            using var transport = new LoopbackTransport();
            using var session = new ProtocolSession(
                transport,
                new DelimiterFrameDecoder(opts),
                null,
                FrameMatchers.SingleFlight(),
                new SessionOptions { UnsolicitedQueueCapacity = 512 });

            const int frameCount = 200;
            int stopFlushing = 0;
            var flushThreads = new Thread[4];
            for (int t = 0; t < flushThreads.Length; t++)
            {
                flushThreads[t] = new Thread(() =>
                {
                    while (Interlocked.CompareExchange(ref stopFlushing, 0, 0) == 0)
                    {
                        try { session.FlushStaleRx(); } catch { break; }
                    }
                });
                flushThreads[t].IsBackground = true;
                flushThreads[t].Start();
            }

            var sb = new StringBuilder();
            for (int i = 0; i < frameCount; i++)
            {
                sb.Append(i).Append('\n');
            }
            transport.EnqueueIncomingChunked(Encoding.ASCII.GetBytes(sb.ToString()), maxChunkSize: 7);

            for (int expected = 0; expected < frameCount; expected++)
            {
                Assert(session.TryReadUnsolicited(out FrameLease? lease, 2000) && lease != null, $"Missing frame {expected}");
                using (lease!)
                {
                    int actual = int.Parse(BinarySpanPrimitives.ReadAscii(lease!.FrameSpan));
                    Assert(actual == expected, $"Out-of-order frame: expected {expected}, actual {actual}");
                }
            }

            Interlocked.Exchange(ref stopFlushing, 1);
            for (int t = 0; t < flushThreads.Length; t++) flushThreads[t].Join(1000);
        }

        private static void TestTcpRecordingAndJsonlReplay()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var serverDone = new ManualResetEventSlim(false);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    using var client = listener.AcceptTcpClient();
                    using var stream = client.GetStream();
                    byte[] buf = new byte[64];
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n > 0)
                    {
                        stream.Write(buf, 0, n);
                        stream.Flush();
                    }
                }
                finally
                {
                    serverDone.Set();
                }
            });

            var captureWriter = new StringWriter();
            var opts = new DelimiterFrameOptions { EndDelimiter = new byte[] { (byte)'\n' } };
            var enc = new DelimiterFrameEncoder(null, opts.EndDelimiter);

            using (var log = new CaptureLogWriter(captureWriter, ownsWriter: false))
            using (var tcp = new TcpByteTransport("127.0.0.1", port))
            using (var recording = new RecordingByteTransport(tcp, log))
            using (var session = new ProtocolSession(recording, new DelimiterFrameDecoder(opts), enc))
            {
                string echo = session.Request(
                    Encoding.ASCII.GetBytes("PING-NET40"),
                    FrameMatchKey.SingleFlight,
                    (in FrameView f) =>
                    {
                        string json = FrameReportWriter.FormatJson(in f);
                        Assert(json.IndexOf("\"isValid\":true", StringComparison.Ordinal) >= 0, "FrameReportWriter JSON invalid");
                        return BinarySpanPrimitives.ReadAscii(f.Frame);
                    },
                    timeoutMs: 2000);
                Assert(echo == "PING-NET40", $"TCP echo mismatch: '{echo}'");
            }

            listener.Stop();
            serverDone.Wait(2000);

            var records = CaptureLogReader.ReadAll(new StringReader(captureWriter.ToString()));
            Assert(records.Count >= 2, $"Expected >= 2 capture records, got {records.Count}");

            int replayed = 0;
            using (var replayDec = new DelimiterFrameDecoder(opts))
            {
                CaptureLogReader.Replay(records, replayDec, (in FrameView f) =>
                {
                    if (f.IsValid) replayed++;
                });
            }
            Assert(replayed == 1, $"Expected 1 replayed frame, got {replayed}");

            // Also verify parsing the repo's real noisy-sticky-frames.jsonl capture on net40.
            string samplePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\..\examples\captures\noisy-sticky-frames.jsonl"));
            if (File.Exists(samplePath))
            {
                var sampleRecords = CaptureLogReader.ReadFile(samplePath);
                int validCount = 0;
                int timeoutCount = 0;
                using var sampleDec = new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
                    new NibbleMaskEscapePolicy(0xF0, 0xFA, 0xF5),
                    new DelimitedEscapeOptions { IncludeDelimiters = true, InterByteTimeoutMs = 100 });
                CaptureLogReader.Replay(sampleRecords, sampleDec, (in FrameView f) =>
                {
                    if (f.IsValid) validCount++;
                    else if (f.Anomaly == FrameAnomaly.PartialFrameTimeout) timeoutCount++;
                });
                Assert(validCount == 3 && timeoutCount == 1, $"Sample JSONL replay mismatch: valid={validCount}, timeout={timeoutCount}");
            }
        }

        private static void TestSerialPortOptionsAndValidation()
        {
            var defaults = new SerialPortOptions();
            Assert(!defaults.DtrEnable, "DtrEnable must default to false");
            Assert(!defaults.FlushOnWrite, "FlushOnWrite must default to false");

            using var sp = new SerialPortTransport("COM99", defaults);
            Assert(sp.PortName == "COM99" && !sp.IsOpen, "SerialPortTransport construction check failed");

            bool threw = false;
            try { new SerialPortTransport(""); } catch (ArgumentException) { threw = true; }
            Assert(threw, "Empty port name should throw");
        }

        private static void TestPredicateRequestUntilAndFrameReceived()
        {
            var opts = new DelimiterFrameOptions
            {
                EndDelimiter = new byte[] { (byte)'\r', (byte)'\n' },
                IgnoreEmptyFrames = true
            };
            var enc = new DelimiterFrameEncoder(null, opts.EndDelimiter);
            using var transport = new LoopbackTransport();
            transport.OnTransmit = tx =>
            {
                string cmd = Encoding.ASCII.GetString(tx).Trim();
                if (cmd == "AT+GMR")
                {
                    transport.EnqueueIncoming(Encoding.ASCII.GetBytes("+RING\r\nVER:XP40\r\n"));
                }
                else if (cmd == "AT+CWLAP")
                {
                    transport.EnqueueIncoming(Encoding.ASCII.GetBytes("+CWLAP:A\r\n+RING\r\n+CWLAP:B\r\nOK\r\n"));
                }
            };

            using var session = new ProtocolSession(transport, new DelimiterFrameDecoder(opts), enc);
            int allValidCount = 0;
            int urcCount = 0;
            session.FrameReceived += (in FrameView _) => Interlocked.Increment(ref allValidCount);
            session.UnsolicitedFrameReceived += (in FrameView f) =>
            {
                if (BinarySpanPrimitives.ReadAscii(f.Frame) == "+RING")
                    Interlocked.Increment(ref urcCount);
            };

            string ver = session.Request(
                Encoding.ASCII.GetBytes("AT+GMR"),
                (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame).StartsWith("VER:", StringComparison.Ordinal),
                (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame),
                timeoutMs: 2000);
            Assert(ver == "VER:XP40", $"Predicate request mismatch: '{ver}'");

            List<string> lines = session.RequestUntil(
                Encoding.ASCII.GetBytes("AT+CWLAP"),
                (in FrameView f) => !BinarySpanPrimitives.ReadAscii(f.Frame).StartsWith("+RING", StringComparison.Ordinal),
                (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame) == "OK",
                (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame),
                maxFrames: 16,
                timeoutMs: 2000);

            Assert(lines.Count == 3 && lines[0] == "+CWLAP:A" && lines[1] == "+CWLAP:B" && lines[2] == "OK", "RequestUntil mismatch");
            Assert(urcCount == 2, $"Expected 2 URCs, got {urcCount}");
            Assert(allValidCount == 6, $"Expected 6 FrameReceived events, got {allValidCount}");
        }

        private static void TestMigrationHintsMetadata()
        {
            var m = typeof(ModernToNet40MigrationHints).GetMethod("SendAsync");
            Assert(m != null, "Expected SendAsync migration hint");
            var attr = (ObsoleteAttribute?)Attribute.GetCustomAttribute(m!, typeof(ObsoleteAttribute));
            Assert(attr != null && attr.IsError && attr.Message.IndexOf("SFMIG102", StringComparison.Ordinal) >= 0,
                "Expected SFMIG102 Obsolete error attribute");
        }
    }
}
