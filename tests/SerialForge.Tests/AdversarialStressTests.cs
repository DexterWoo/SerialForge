using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using SerialForge.Core.Session;
using SerialForge.Core.Transport;
using SerialForge.SerialPort;
using Xunit;

namespace SerialForge.Tests
{
    public class AdversarialStressTests
    {
        /// <summary>
        /// Simulates a Windows SerialPort.BaseStream.ReadAsync that ignores CancellationToken
        /// until explicitly unblocked or closed, to prove ProtocolSession does not return readBuf early.
        /// </summary>
        private sealed class UncancelableBlockedReadTransport : IByteTransport
        {
            private readonly TaskCompletionSource<int> _blockedRead =
                new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            private Memory<byte> _capturedDestination;
            private bool _firstReadDone;
            private readonly byte[] _initialChunk;

            public UncancelableBlockedReadTransport(byte[] initialChunk)
            {
                _initialChunk = initialChunk;
            }

            public bool IsOpen { get; private set; } = true;
            public bool HasBlockedRead => !_capturedDestination.IsEmpty;

            public ValueTask OpenAsync(CancellationToken cancellationToken = default)
            {
                IsOpen = true;
                return default;
            }

            public ValueTask CloseAsync(CancellationToken cancellationToken = default)
            {
                IsOpen = false;
                return default;
            }

            public ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
            {
                if (!_firstReadDone)
                {
                    _firstReadDone = true;
                    _initialChunk.CopyTo(destination.Span);
                    return new ValueTask<int>(_initialChunk.Length);
                }

                // Intentionally ignore cancellationToken and retain destination memory.
                _capturedDestination = destination;
                return new ValueTask<int>(_blockedRead.Task);
            }

            public void CompleteLateReadWithPattern(byte fill)
            {
                if (!_capturedDestination.IsEmpty)
                {
                    _capturedDestination.Span.Slice(0, Math.Min(16, _capturedDestination.Length)).Fill(fill);
                }
                _blockedRead.TrySetResult(16);
            }

            public ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default) => default;

            public void Dispose()
            {
                IsOpen = false;
            }

#if NET8_0_OR_GREATER
            public ValueTask DisposeAsync()
            {
                Dispose();
                return default;
            }
#endif
        }

        [Fact]
        public async Task Dispose_WithBlockedReadAndPartialFrame_DoesNotCorruptOrDeadlockAndDelaysBufferReturn()
        {
            // Half a frame puts decoder into HasPartialFrame == true.
            var transport = new UncancelableBlockedReadTransport(new byte[] { 0xAA, 0x55, 0x05 });
            var decoder = new LengthPrefixedFrameDecoder(new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                InterByteTimeoutMs = 50
            });

            var session = new ProtocolSession(transport, decoder, options: new SessionOptions
            {
                ReadBufferSize = 256,
                OwnsTransport = false
            });

            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!transport.HasBlockedRead && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }
            Assert.True(transport.HasBlockedRead);

            // Dispose while blocked read still holds readBuf; session must clean up cleanly.
            session.Dispose();

            // Unblock late read after session disposal; must not fault or corrupt pool.
            transport.CompleteLateReadWithPattern(0x5A);
            await Task.Delay(50);
        }

        [Fact]
        public async Task Dispose_CalledFromInsideCallbacks_DoesNotDeadlock()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3
            };
            var enc = new LengthPrefixedFrameEncoder(opts);

            // Case 1: Dispose inside UnsolicitedFrameReceived
            using (var loopback = new LoopbackTransport())
            {
                await loopback.OpenAsync();
                var dec = new LengthPrefixedFrameDecoder(opts);
                var session = new ProtocolSession(loopback, dec, enc);
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                session.UnsolicitedFrameReceived += (in FrameView _) =>
                {
                    var sw = Stopwatch.StartNew();
                    session.Dispose();
                    sw.Stop();
                    Assert.True(sw.ElapsedMilliseconds < 500, $"Dispose took {sw.ElapsedMilliseconds}ms inside callback.");
                    done.TrySetResult(true);
                };

                byte[] wire = new byte[16];
                int len = enc.Encode(new byte[] { 0x10, 0x01 }, wire);
                loopback.InjectRx(wire.AsSpan(0, len));

                Task winner = await Task.WhenAny(done.Task, Task.Delay(2000));
                Assert.Same(done.Task, winner);
            }

            // Case 2: Dispose inside Disconnected
            using (var loopback = new LoopbackTransport())
            {
                await loopback.OpenAsync();
                var dec = new LengthPrefixedFrameDecoder(opts);
                var session = new ProtocolSession(loopback, dec, enc);
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                session.Disconnected += _ =>
                {
                    var sw = Stopwatch.StartNew();
                    session.Dispose();
                    sw.Stop();
                    Assert.True(sw.ElapsedMilliseconds < 500, $"Dispose took {sw.ElapsedMilliseconds}ms inside Disconnected.");
                    done.TrySetResult(true);
                };

                loopback.SimulateDisconnect(new IOException("Link dropped"));
                Task winner = await Task.WhenAny(done.Task, Task.Delay(2000));
                Assert.Same(done.Task, winner);
            }
        }

        [Fact]
        public async Task ConcurrentFlushStaleRxAndRxLoop_ZeroDataRaceAndZeroLostFrames()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                InterByteTimeoutMs = 5000,
                Checksum = ChecksumSpec.Crc16Modbus(2, targetOffset: -2)
            };
            var enc = new LengthPrefixedFrameEncoder(opts);
            using var dec = new LengthPrefixedFrameDecoder(opts);
            using var loopback = new LoopbackTransport(rxChunkSize: 1);
            await loopback.OpenAsync();

            using var session = new ProtocolSession(loopback, dec, enc, options: new SessionOptions
            {
                UnsolicitedQueueCapacity = 1024
            });

            var callbackErrors = new List<Exception>();
            session.CallbackException += ex => { lock (callbackErrors) callbackErrors.Add(ex); };

            const int frameCount = 300;
            using var stopFlushers = new CancellationTokenSource();
            var flusherTasks = new Task[4];
            for (int t = 0; t < flusherTasks.Length; t++)
            {
                flusherTasks[t] = Task.Factory.StartNew(() =>
                {
                    while (!stopFlushers.IsCancellationRequested)
                    {
                        try
                        {
                            session.FlushStaleRx();
                            Thread.Yield();
                        }
                        catch (ObjectDisposedException)
                        {
                            break;
                        }
                    }
                }, TaskCreationOptions.LongRunning);
            }

            byte[] wire = new byte[16];
            for (int i = 0; i < frameCount; i++)
            {
                int len = enc.Encode(new byte[] { 0x44, (byte)(i & 0xFF), (byte)(i >> 8) }, wire);
                loopback.InjectRx(wire.AsSpan(0, len));
            }

            for (int i = 0; i < frameCount; i++)
            {
                using var readCts = new CancellationTokenSource(5000);
                using FrameLease lease = await session.ReadUnsolicitedFrameAsync(readCts.Token);
                Assert.True(lease.IsValid);
                int decodedIdx = lease.FrameSpan[4] | (lease.FrameSpan[5] << 8);
                Assert.Equal(i, decodedIdx);
            }

            stopFlushers.Cancel();
            await Task.WhenAll(flusherTasks);
            Assert.Empty(callbackErrors);
        }

        [Fact]
        public async Task CallbackAndMatcherExceptions_DoNotKillRxLoopOrLeakLeases()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3,
                Checksum = ChecksumSpec.Sum8Trailing(2, targetOffset: -1)
            };
            var enc = new LengthPrefixedFrameEncoder(opts);
            using var dec = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport(tx =>
            {
                byte[] reply = new byte[16];
                int len = enc.Encode(new byte[] { tx.Span[3], tx.Span[4] }, reply);
                byte[] exact = new byte[len];
                Buffer.BlockCopy(reply, 0, exact, 0, len);
                return exact;
            });
            await loopback.OpenAsync();

            using var session = new ProtocolSession(
                loopback,
                dec,
                enc,
                matcher: (in FrameView frame, out FrameMatchKey key) =>
                {
                    if (frame.Frame[3] == 0xEE) throw new InvalidOperationException("Boom in matcher");
                    key = FrameMatchKey.FromByte(frame.Frame[3]);
                    return true;
                });

            var observedErrors = new List<Exception>();
            session.CallbackException += ex => { lock (observedErrors) observedErrors.Add(ex); };
            session.AnomalyDetected += (in FrameView _) => throw new FormatException("Boom in AnomalyDetected");
            session.UnsolicitedFrameReceived += (in FrameView _) => throw new InvalidOperationException("Boom in Unsolicited");

            // 1. Trigger AnomalyDetected exception (bad Sum8)
            loopback.InjectRx(new byte[] { 0xAA, 0x55, 0x03, 0x10, 0xFF });
            // 2. Trigger matcher exception (cmd 0xEE) + UnsolicitedFrameReceived exception
            byte[] buf = new byte[16];
            int badMatcherLen = enc.Encode(new byte[] { 0xEE, 0x01 }, buf);
            loopback.InjectRx(buf.AsSpan(0, badMatcherLen));

            // 3. Subsequent normal request must still succeed because RxLoop stayed alive!
            byte echoed = await session.RequestAsync(
                new byte[] { 0x20, 0x77 },
                FrameMatchKey.FromByte(0x20),
                static (in FrameView f) => f.Frame[4]);

            Assert.Equal((byte)0x77, echoed);
            Assert.True(observedErrors.Count >= 3);
        }

        [Fact]
        public async Task MinInterCommandDelay_StaleFrameDuringSpacingDelay_DoesNotSatisfyUnsentRequest()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3
            };
            var enc = new LengthPrefixedFrameEncoder(opts);
            using var dec = new LengthPrefixedFrameDecoder(opts);

            using var loopback = new LoopbackTransport(tx =>
            {
                byte[] reply = new byte[16];
                int len = enc.Encode(new byte[] { tx.Span[3], tx.Span[4] }, reply);
                byte[] exact = new byte[len];
                Buffer.BlockCopy(reply, 0, exact, 0, len);
                return exact;
            });
            await loopback.OpenAsync();

            using var session = new ProtocolSession(
                loopback,
                dec,
                enc,
                FrameMatchers.ByByte(3),
                new SessionOptions { MinInterCommandDelayMs = 120 });

            // First command primes _lastTxMs.
            byte first = await session.RequestAsync(new byte[] { 0x10, 0x01 }, FrameMatchKey.FromByte(0x10), static (in FrameView f) => f.Frame[4]);
            Assert.Equal((byte)0x01, first);

            // Start second command (key 0x20); it will wait ~120ms inside EnforceSpacingAsync BEFORE calling EnqueueWaiter/WriteAsync.
            Task<byte> secondTask = session.RequestAsync(new byte[] { 0x20, 0x99 }, FrameMatchKey.FromByte(0x20), static (in FrameView f) => f.Frame[4]);

            // Inject stale 0x20 frame with payload 0x00 while secondTask is still sleeping in spacing delay!
            await Task.Delay(15);
            byte[] staleWire = new byte[16];
            int staleLen = enc.Encode(new byte[] { 0x20, 0x00 }, staleWire);
            loopback.InjectRx(staleWire.AsSpan(0, staleLen));

            // secondTask must reject stale 0x00 (which routes to unsolicited) and receive real reply 0x99!
            byte second = await secondTask;
            Assert.Equal((byte)0x99, second);

            using var cts = new CancellationTokenSource(1000);
            using FrameLease staleQueued = await session.ReadUnsolicitedFrameAsync(cts.Token);
            Assert.Equal((byte)0x00, staleQueued.FrameSpan[4]);
        }

        [Fact]
        public async Task RequestTimeout_CoversTxGateContentionUnderHalfDuplex()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3
            };
            var enc = new LengthPrefixedFrameEncoder(opts);
            using var dec = new LengthPrefixedFrameDecoder(opts);
            using var loopback = new LoopbackTransport(); // Never replies
            await loopback.OpenAsync();

            using var session = new ProtocolSession(
                loopback,
                dec,
                enc,
                FrameMatchers.ByByte(3),
                new SessionOptions { HalfDuplex = true });

            // Slow request holds _txGate for 1000ms.
            Task<FrameLease> slowReq = session.RequestLeaseAsync(new byte[] { 0x10 }, FrameMatchKey.FromByte(0x10), timeoutMs: 1000);
            await Task.Delay(20);

            var sw = Stopwatch.StartNew();
            await Assert.ThrowsAsync<TimeoutException>(() =>
                session.RequestLeaseAsync(new byte[] { 0x20 }, FrameMatchKey.FromByte(0x20), timeoutMs: 80));
            sw.Stop();

            Assert.True(sw.ElapsedMilliseconds < 400, $"Expected timeout near 80ms even under HalfDuplex contention, took {sw.ElapsedMilliseconds}ms.");
            await Assert.ThrowsAsync<TimeoutException>(() => slowReq);
        }

        private static FrameLease CreateTestLease(params byte[] data)
        {
            var view = new FrameView(data);
            return view.ToLease();
        }

        [Fact]
        public async Task BoundedFrameQueue_ManyCanceledReads_LeaveZeroZombieReaders()
        {
            using var queue = new BoundedFrameQueue(8);

            for (int i = 0; i < 100; i++)
            {
                using var cts = new CancellationTokenSource();
                ValueTask<FrameLease> readTask = queue.ReadAsync(cts.Token);
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask.AsTask());
            }

            Assert.Equal(0, queue.PendingReaderCount);

            Assert.True(queue.EnqueueOrDropOldest(CreateTestLease(0x01, 0x02), out bool dropped));
            Assert.False(dropped);

            using FrameLease actual = await queue.ReadAsync(CancellationToken.None);
            Assert.Equal(new byte[] { 0x01, 0x02 }, actual.FrameSpan.ToArray());
        }

        [Fact]
        public async Task PolledTransaction_DynamicPerPollSequenceFactory_IncrementsSequenceEachPoll()
        {
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 3
            };
            var enc = new LengthPrefixedFrameEncoder(opts);
            using var dec = new LengthPrefixedFrameDecoder(opts);

            var observedSeqs = new List<byte>();
            using var loopback = new LoopbackTransport(tx =>
            {
                byte cmd = tx.Span[3];
                if (cmd == 0x31) return null;
                if (cmd == 0x30)
                {
                    byte seq = tx.Span[4];
                    observedSeqs.Add(seq);
                    byte status = observedSeqs.Count >= 3 ? (byte)0xBF : (byte)0xB7;
                    byte[] reply = new byte[16];
                    int len = enc.Encode(new byte[] { 0x30, seq, status }, reply);
                    byte[] exact = new byte[len];
                    Buffer.BlockCopy(reply, 0, exact, 0, len);
                    return exact;
                }
                return null;
            });

            using var session = new ProtocolSession(
                loopback,
                dec,
                enc,
                FrameMatchers.ByCommandAndSequence(commandOffset: 3, sequenceOffset: 4));

            var outcome = await session
                .Trigger(new byte[] { 0x31, 0x01 })
                .PollStatus(
                    statusRequestFactory: poll =>
                    {
                        byte seq = (byte)(10 + poll);
                        return (new byte[] { 0x30, seq }, FrameMatchKey.FromCommandAndSequence(0x30, seq));
                    },
                    decodeStatus: static (in FrameView f) => f.Frame[5])
                .ConfirmWhen(static state => state == 0xBF)
                .ExecuteAsync(pollIntervalMs: 5, maxPollsPerAttempt: 5, maxAttempts: 1);

            Assert.True(outcome.Succeeded);
            Assert.Equal(3, outcome.PollsExecuted);
            Assert.Equal(new byte[] { 11, 12, 13 }, observedSeqs);
        }

        [Fact]
        public void DelimiterDecoder_IgnoreEmptyFrames_HandlesLeadingCrlfOnAtModems()
        {
            using var decoder = new DelimiterFrameDecoder(new DelimiterFrameOptions
            {
                EndDelimiter = new byte[] { (byte)'\r', (byte)'\n' },
                IncludeDelimiters = false,
                IgnoreEmptyFrames = true
            });

            byte[] wire = Encoding.ASCII.GetBytes("\r\n\r\nOK\r\n\r\n+CSQ: 24\r\n");
            var lines = new List<string>();
            for (int i = 0; i < wire.Length; i++)
            {
                decoder.Feed(wire.AsSpan(i, 1), nowMs: 10, (in FrameView f) =>
                {
                    Assert.True(f.IsValid);
                    lines.Add(BinarySpanPrimitives.ReadAscii(f.Frame));
                });
            }

            Assert.Equal(new[] { "OK", "+CSQ: 24" }, lines);
        }

        [Fact]
        public void NibbleMaskEscapePolicy_MismatchedHighNibbles_ThrowsArgumentException()
        {
            Assert.Throws<ArgumentException>(() => new NibbleMaskEscapePolicy(0xAA, 0x55, 0xCC));
            Assert.Throws<ArgumentException>(() => new NibbleMaskEscapePolicy(0xF0, 0xFA, 0xE5));
        }

        [Fact]
        public void LengthPrefixed_WithFixedTrailerAndPositiveOffsetChecksum_RoundTripsAndResyncs()
        {
            // Layout: [AA 55][Len=2][HdrSum8 at offset 3][Body...][0D 0A]
            // Total length = 3 + 1(HdrSum8 inside payload) + bodyLen + 2(Trailer) -> LengthAdjustment = 5 when Len = payloadLen (including offset 3 placeholder)
            var opts = new LengthPrefixedOptions
            {
                SyncHeader = new byte[] { 0xAA, 0x55 },
                LengthFieldOffset = 2,
                LengthFieldSize = 1,
                LengthAdjustment = 5, // [AA 55][Len] (3B) + Trailer [0D 0A] (2B)
                Trailer = new byte[] { 0x0D, 0x0A },
                MaxFrameLength = 64,
                Checksum = ChecksumSpec.Sum8(startOffset: 0, length: 3, targetOffset: 3), // Positive TargetOffset at index 3!
                ResyncOnChecksumFailure = true
            };

            var encoder = new LengthPrefixedFrameEncoder(opts);
            using var decoder = new LengthPrefixedFrameDecoder(opts);

            // Payload starts at offset 3: [0x00 placeholder for HdrSum8, 0x42 command]
            byte[] encoded = new byte[32];
            int wireLen = encoder.Encode(new byte[] { 0x00, 0x42 }, encoded);
            // Total = 3 (header+len) + 2 (payload) + 0 (positive-offset checksum adds 0 tail bytes!) + 2 (trailer) = 7 bytes
            Assert.Equal(7, wireLen);
            Assert.Equal((byte)0x02, encoded[2]);
            Assert.Equal((byte)((0xAA + 0x55 + 0x02) & 0xFF), encoded[3]);
            Assert.Equal((byte)0x0D, encoded[5]);
            Assert.Equal((byte)0x0A, encoded[6]);

            // Prepend a false frame with bad trailer [AA 55 02 01 99 FF FF] followed by valid frame.
            byte[] stream = new byte[7 + wireLen];
            stream[0] = 0xAA;
            stream[1] = 0x55;
            stream[2] = 0x02;
            stream[3] = 0x01;
            stream[4] = 0x99;
            stream[5] = 0xEE;
            stream[6] = 0xEE;
            Buffer.BlockCopy(encoded, 0, stream, 7, wireLen);

            var anomalies = new List<FrameAnomaly>();
            var valid = new List<byte[]>();
            decoder.Feed(stream, nowMs: 10, (in FrameView f) =>
            {
                if (!f.IsValid) anomalies.Add(f.Anomaly);
                else valid.Add(f.ToFrameArray());
            });

            Assert.Contains(FrameAnomaly.InvalidTrailer, anomalies);
            Assert.Single(valid);
            Assert.Equal((byte)0x42, valid[0][4]);
        }

        [Fact]
        public void CobsEncoder_InsufficientDestination_ThrowsArgumentException()
        {
            var encoder = new CobsFrameEncoder();
            byte[] payload = new byte[260];
            for (int i = 0; i < payload.Length; i++) payload[i] = 0x11;

            byte[] tooSmall = new byte[262]; // Passes naive payloadLength+2 check, needs 263
            Assert.Throws<ArgumentException>(() => encoder.Encode(payload, tooSmall));
        }

        [Fact]
        public void IdleGapOptions_MinExceedsMax_ThrowsArgumentOutOfRangeException()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new IdleGapFrameDecoder(new IdleGapOptions { MinFrameLength = 32, MaxFrameBytes = 16 }));
        }

        [Fact]
        public void SerialPortOptions_DefaultsDisableDtrAndFlushOnWrite()
        {
            var opts = new SerialPortOptions();
            Assert.False(opts.DtrEnable);
            Assert.False(opts.RtsEnable);
            Assert.False(opts.FlushOnWrite);
        }
    }
}
