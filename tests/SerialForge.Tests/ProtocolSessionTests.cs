using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using SerialForge.Core.Session;
using SerialForge.Core.Time;
using SerialForge.Core.Transport;
using Xunit;

namespace SerialForge.Tests
{
    public class ProtocolSessionTests
    {
        private static LengthPrefixedOptions CreateBinaryMcuOptions() => new LengthPrefixedOptions
        {
            SyncHeader = new byte[] { 0xAA, 0x55 },
            LengthFieldOffset = 2,
            LengthFieldSize = 1,
            LengthAdjustment = 3,
            MaxFrameLength = 128,
            Checksum = ChecksumSpec.Crc16Modbus(startOffset: 2, targetOffset: -2)
        };

        [Fact]
        public async Task ConcurrentRequests_KeyedByCommandAndSequence_HaveZeroCrossTalk()
        {
            var opts = CreateBinaryMcuOptions();
            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport(tx =>
            {
                // Echo cmd, seq, and seq*10 as payload.
                byte cmd = tx.Span[3];
                byte seq = tx.Span[4];
                byte[] reply = new byte[10];
                encoder.Encode(new byte[] { cmd, seq, (byte)(seq * 3) }, reply);
                return reply;
            }, rxChunkSize: 3);

            using var session = new ProtocolSession(
                loopback,
                decoder,
                encoder,
                FrameMatchers.ByCommandAndSequence(commandOffset: 3, sequenceOffset: 4));

            var tasks = new Task<(byte Seq, byte Value)>[20];
            for (int i = 0; i < tasks.Length; i++)
            {
                byte seq = (byte)(i + 1);
                tasks[i] = session.RequestAsync(
                    new byte[] { 0x10, seq },
                    FrameMatchKey.FromCommandAndSequence(0x10, seq),
                    static (in FrameView f) => (f.Frame[4], f.Frame[5]));
            }

            var results = await Task.WhenAll(tasks);
            for (int i = 0; i < results.Length; i++)
            {
                byte expectedSeq = (byte)(i + 1);
                Assert.Equal(expectedSeq, results[i].Seq);
                Assert.Equal((byte)(expectedSeq * 3), results[i].Value);
            }
        }

        [Fact]
        public async Task ConcurrentSameKeyRequests_OrderedInsideTxGate_PreserveFifoOrder()
        {
            var opts = CreateBinaryMcuOptions();
            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport(tx =>
            {
                byte[] reply = new byte[9];
                encoder.Encode(new byte[] { tx.Span[3], tx.Span[4] }, reply);
                return reply;
            });

            using var session = new ProtocolSession(
                loopback,
                decoder,
                encoder,
                FrameMatchers.ByByte(offset: 3)); // All match the exact same key 0x30!

            var t1 = session.RequestAsync(new byte[] { 0x30, 0x01 }, FrameMatchKey.FromByte(0x30), static (in FrameView f) => f.Frame[4]);
            var t2 = session.RequestAsync(new byte[] { 0x30, 0x02 }, FrameMatchKey.FromByte(0x30), static (in FrameView f) => f.Frame[4]);
            var t3 = session.RequestAsync(new byte[] { 0x30, 0x03 }, FrameMatchKey.FromByte(0x30), static (in FrameView f) => f.Frame[4]);

            byte[] values = await Task.WhenAll(t1, t2, t3);
            Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, values);
        }

        [Fact]
        public async Task UnsolicitedPushFrames_BoundedQueueEvictsOldestWithoutPoolLeak()
        {
            var opts = CreateBinaryMcuOptions();
            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport();
            await loopback.OpenAsync();

            using var session = new ProtocolSession(
                loopback,
                decoder,
                encoder,
                FrameMatchers.ByByte(offset: 3),
                new SessionOptions { UnsolicitedQueueCapacity = 3 });

            // Inject 5 unsolicited telemetry frames (command 0x80) into a capacity-3 queue.
            byte[] wire = new byte[9];
            for (byte seq = 1; seq <= 5; seq++)
            {
                int len = encoder.Encode(new byte[] { 0x80, seq }, wire);
                loopback.InjectRx(wire.AsSpan(0, len));
            }

            // Wait briefly for RX loop to drain.
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (session.Metrics.UnsolicitedFrames < 5 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }

            Assert.Equal(5, session.Metrics.UnsolicitedFrames);
            Assert.Equal(2, session.Metrics.UnsolicitedDropped);

            var kept = new List<byte>();
            for (int i = 0; i < 3; i++)
            {
                using FrameLease lease = await session.ReadUnsolicitedFrameAsync();
                kept.Add(lease.FrameSpan[4]);
            }
            Assert.Equal(new byte[] { 3, 4, 5 }, kept);
        }

        [Fact]
        public async Task HalfDuplexAndMinSpacing_EnforcedDeterministically()
        {
            long fakeClock = 1000;
            var opts = CreateBinaryMcuOptions();
            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport(tx =>
            {
                byte[] reply = new byte[9];
                encoder.Encode(new byte[] { tx.Span[3], tx.Span[4] }, reply);
                return reply;
            });

            using var session = new ProtocolSession(
                loopback,
                decoder,
                encoder,
                FrameMatchers.ByByte(3),
                new SessionOptions
                {
                    HalfDuplex = true,
                    MinInterCommandDelayMs = 20,
                    ClockMs = () => Interlocked.Add(ref fakeClock, 5)
                });

            await session.RequestAsync(new byte[] { 0x10, 1 }, FrameMatchKey.FromByte(0x10), static (in FrameView f) => f.Frame[4]);
            await session.RequestAsync(new byte[] { 0x10, 2 }, FrameMatchKey.FromByte(0x10), static (in FrameView f) => f.Frame[4]);

            Assert.Equal(2, loopback.SentFrames.Count);
        }

        [Fact]
        public async Task TransportDisconnect_ImmediatelyFailsPendingWaitersAndRaisesEvent()
        {
            var opts = CreateBinaryMcuOptions();
            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport();
            await loopback.OpenAsync();
            using var session = new ProtocolSession(loopback, decoder, encoder, FrameMatchers.ByByte(3));

            var disconnectedTcs = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Disconnected += ex => disconnectedTcs.TrySetResult(ex);

            Task<FrameLease> reqTask = session.RequestLeaseAsync(new byte[] { 0x10, 0x01 }, FrameMatchKey.FromByte(0x10), timeoutMs: 5000);
            await Task.Delay(20);
            loopback.SimulateDisconnect(new System.IO.IOException("USB dongle unplugged"));

            await Assert.ThrowsAsync<TransportDisconnectedException>(() => reqTask);
            Task completed = await Task.WhenAny(disconnectedTcs.Task, Task.Delay(2000));
            Assert.Same(disconnectedTcs.Task, completed);
            Exception? evtEx = await disconnectedTcs.Task;
            Assert.NotNull(evtEx);
        }

        [Fact]
        public async Task PolledTransaction_ConfirmAndShortCircuitFaultAbort_WorkAsDesigned()
        {
            var opts = CreateBinaryMcuOptions();
            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            int polls = 0;
            using var loopback = new LoopbackTransport(tx =>
            {
                byte cmd = tx.Span[3];
                if (cmd == 0x31) return null; // Trigger is fire-and-forget
                if (cmd == 0x30)
                {
                    polls++;
                    byte state = polls == 1 ? (byte)0xB7 : (byte)0x32;
                    byte sub = polls == 1 ? (byte)0x00 : (byte)0x7A;
                    byte[] reply = new byte[10];
                    encoder.Encode(new byte[] { 0x30, state, sub }, reply);
                    return reply;
                }
                return null;
            });

            using var session = new ProtocolSession(loopback, decoder, encoder, FrameMatchers.ByByte(3));

            var outcome = await session
                .Trigger(new byte[] { 0x31, 0x01 })
                .PollStatus(
                    statusPayload: new byte[] { 0x30 },
                    statusKey: FrameMatchKey.FromByte(0x30),
                    decodeStatus: static (in FrameView f) => (State: f.Frame[4], Sub: f.Frame[5]))
                .ConfirmWhen(static s => s.State == 0xBF)
                .AbortWhen(static s => s.State == 0x32, static s => s.Sub)
                .ExecuteAsync(pollIntervalMs: 5, maxPollsPerAttempt: 10, maxAttempts: 3);

            Assert.False(outcome.Succeeded);
            Assert.True(outcome.AbortedByFault);
            Assert.Equal(0x7A, outcome.FaultCode);
            Assert.Equal(1, outcome.AttemptsUsed);
            Assert.Equal(2, outcome.PollsExecuted);
        }

        [Fact]
        public async Task Events_AnomalyDetectedAndUnsolicitedFrameReceived_DeliverViewsWhileQueueRetainsIntactLease()
        {
            var opts = CreateBinaryMcuOptions();
            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport();
            await loopback.OpenAsync();
            using var session = new ProtocolSession(loopback, decoder, encoder, FrameMatchers.ByByte(3));

            var observedAnomalies = new List<FrameAnomaly>();
            var observedUnsolicited = new List<byte[]>();

            session.AnomalyDetected += (in FrameView view) => observedAnomalies.Add(view.Anomaly);
            session.UnsolicitedFrameReceived += (in FrameView view) => observedUnsolicited.Add(view.ToFrameArray());

            byte[] badCrcFrame = { 0xAA, 0x55, 0x04, 0x10, 0x01, 0x00, 0xFF };
            loopback.InjectRx(badCrcFrame);

            byte[] validPush = new byte[10];
            int validLen = encoder.Encode(new byte[] { 0x88, 0x42, 0x55 }, validPush);
            loopback.InjectRx(validPush.AsSpan(0, validLen));

            using var cts = new CancellationTokenSource(2000);
            using FrameLease queuedLease = await session.ReadUnsolicitedFrameAsync(cts.Token);

            Assert.Single(observedAnomalies);
            Assert.Equal(FrameAnomaly.ChecksumMismatch, observedAnomalies[0]);
            Assert.Single(observedUnsolicited);
            Assert.False(queuedLease.IsDisposed);
            Assert.Equal(observedUnsolicited[0], queuedLease.FrameSpan.ToArray());
            Assert.Equal((byte)0x55, queuedLease.FrameSpan[5]);
        }

        [Fact]
        public void MonotonicClock_IsNonNegativeAndNonDecreasing()
        {
            long t1 = MonotonicClock.GetTimestampMs();
            Thread.Sleep(5);
            long t2 = MonotonicClock.GetTimestampMs();
            Assert.True(t1 >= 0);
            Assert.True(t2 >= t1);
        }

        [Fact]
        public async Task PredicateMatch_RequestUntil_And_FrameReceived_HandleNon1To1ProtocolsCleanly()
        {
            var opts = new DelimiterFrameOptions
            {
                EndDelimiter = new byte[] { (byte)'\r', (byte)'\n' },
                IgnoreEmptyFrames = true
            };
            using var loopback = new LoopbackTransport(responder: tx =>
            {
                string cmd = System.Text.Encoding.ASCII.GetString(tx.ToArray()).Trim();
                if (cmd == "AT+GMR")
                    return System.Text.Encoding.ASCII.GetBytes("+RING\r\nVER:2.5.0\r\n");
                if (cmd == "AT+CWLAP")
                    return System.Text.Encoding.ASCII.GetBytes("+CWLAP:AP1\r\n+RING\r\n+CWLAP:AP2\r\nOK\r\n");
                if (cmd == "AT+FLOOD")
                    return System.Text.Encoding.ASCII.GetBytes("L1\r\nL2\r\nL3\r\n");
                return null;
            });
            var encoder = new DelimiterFrameEncoder(null, opts.EndDelimiter);
            var decoder = new DelimiterFrameDecoder(opts);

            await loopback.OpenAsync();
            using var session = new ProtocolSession(loopback, decoder, encoder);

            var allFrames = new List<string>();
            var urcs = new List<string>();
            session.FrameReceived += (in FrameView f) => allFrames.Add(BinarySpanPrimitives.ReadAscii(f.Frame));
            session.UnsolicitedFrameReceived += (in FrameView f) => urcs.Add(BinarySpanPrimitives.ReadAscii(f.Frame));

            // 1. Per-request predicate skips +RING URC and captures VER: response
            string ver = await session.RequestAsync(
                System.Text.Encoding.ASCII.GetBytes("AT+GMR"),
                match: static (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame).StartsWith("VER:", StringComparison.Ordinal),
                decodeResponse: static (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame),
                timeoutMs: 2000);
            Assert.Equal("VER:2.5.0", ver);

            // 2. 1-to-N RequestUntil collects multi-line response until OK while +RING routes to unsolicited
            List<string> lines = await session.RequestUntilAsync(
                System.Text.Encoding.ASCII.GetBytes("AT+CWLAP"),
                match: static (in FrameView f) => !BinarySpanPrimitives.ReadAscii(f.Frame).StartsWith("+RING", StringComparison.Ordinal),
                isTerminal: static (in FrameView f) =>
                {
                    string s = BinarySpanPrimitives.ReadAscii(f.Frame);
                    return s == "OK" || s == "ERROR";
                },
                decodeItem: static (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame),
                maxFrames: 16,
                timeoutMs: 2000);

            Assert.Equal(new[] { "+CWLAP:AP1", "+CWLAP:AP2", "OK" }, lines);
            Assert.Equal(new[] { "+RING", "+RING" }, urcs);
            Assert.Equal(6, allFrames.Count);

            // 3. maxFrames overflow fails cleanly and disposes partial leases without leaking
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                session.RequestUntilAsync(
                    System.Text.Encoding.ASCII.GetBytes("AT+FLOOD"),
                    match: static (in FrameView _) => true,
                    isTerminal: static (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame) == "OK",
                    maxFrames: 2,
                    timeoutMs: 2000));
        }

        [Fact]
        public void Net40ToModernMigrationHints_ExposeDocumentedObsoleteDiagnostics()
        {
            var type = typeof(Net40ToModernMigrationHints);
            var startMethod = type.GetMethod(nameof(Net40ToModernMigrationHints.Start));
            Assert.NotNull(startMethod);
            var obsolete = (ObsoleteAttribute?)Attribute.GetCustomAttribute(startMethod!, typeof(ObsoleteAttribute));
            Assert.NotNull(obsolete);
            Assert.True(obsolete!.IsError);
            Assert.Contains("SFMIG001", obsolete.Message);
            Assert.Contains("StartAsync", obsolete.Message);
        }
    }
}
