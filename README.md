# SerialForge

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Targets](https://img.shields.io/badge/.NET-8.0%20%7C%20Standard%202.0-512BD4)
![Version](https://img.shields.io/badge/version-0.5.0-2ea44f)

> **Stop rewriting byte-ring buffers, CRC tables, and `DataReceived` workarounds for every UART device.**

**SerialForge** is a layered, NativeAOT-compatible `.NET 8` / `.NET Standard 2.0` protocol engine for serial ports, RS232/RS485-to-TCP gateways, and arbitrary byte streams. You define framing rules and payload decoding; SerialForge handles streaming reassembly, resynchronization, checksum verification, timeouts, request correlation, unsolicited pushes, and hardware-free capture replay.

## Layered Packages

| Package | Purpose | Dependencies (`net8.0`) | Dependencies (`netstandard2.0`) |
| :--- | :--- | :--- | :--- |
| **`SerialForge.Core`** | Framing decoders/encoders, Span readers/writers, CRCs, session/transaction engine, `LoopbackTransport`, `StreamByteTransport` | **0 external NuGet packages** | `System.Memory`, `System.Threading.Tasks.Extensions` |
| **`SerialForge.SerialPort`** | Async `BaseStream.ReadAsync` transport over `System.IO.Ports` (avoids `SerialPort.DataReceived`; safe `DtrEnable = false` default) | `SerialForge.Core`, `System.IO.Ports` | `SerialForge.Core`, `System.IO.Ports` |
| **`SerialForge.Tcp`** | `TcpClient` / `NetworkStream` transport for RS232/RS485 Ethernet gateways | `SerialForge.Core` | `SerialForge.Core` |
| **`SerialForge.Diagnostics`** | AOT-safe `.jsonl` capture writer/reader, `RecordingByteTransport`, frame JSON formatter | `SerialForge.Core` | `SerialForge.Core`, `System.Text.Json` |

> Need `RJCP.SerialPortStream`, BLE GATT, or named pipes? Wrap any `System.IO.Stream` in `new StreamByteTransport(stream)`.

---

## Architecture

### Layered Package & Component Boundaries

```mermaid
flowchart TB
    subgraph App["Application & CLI Layer"]
        Driver["Device Driver (DTO + FrameReader / FrameWriter)"]
        CLI["SerialForge.Cli (ports / checksum / decode / replay)"]
    end

    subgraph Core["SerialForge.Core (net8.0: 0 external deps | netstandard2.0: System.Memory + Tasks.Extensions)"]
        direction TB
        subgraph SessionLayer["Session & Transaction Engine"]
            Session["ProtocolSession"]
            Polled["PolledTransactionBuilder (Trigger -> PollStatus -> ConfirmWhen / AbortWhen)"]
            Matchers["FrameMatchers (SingleFlight / ByByte / ByCommandAndSequence / UInt16 / Custom)"]
            UnsolQ["BoundedFrameQueue (Drop-Oldest + Automatic Dispose)"]
        end

        subgraph FramingLayer["Framing State Machines & Primitives"]
            Dec["IFrameDecoder Family (LengthPrefixed / DelimitedEscape / Delimiter / FixedLength / COBS / IdleGap)"]
            Enc["IFrameEncoder Family (LengthPrefixed / DelimitedEscape / Delimiter / FixedLength / COBS / Raw)"]
            Own["FrameView (stack-only ref struct) -> FrameLease (single-owner ArrayPool lease)"]
            Util["FrameReader / FrameWriter / ChecksumAlgorithms (256-entry LUTs) / MonotonicClock"]
        end

        subgraph TransportContract["Pull-Based Async Transport Contract"]
            ITrans["IByteTransport (ReadAsync / WriteAsync)"]
            StreamT["StreamByteTransport (Any Stream / RJCP.SerialPortStream / Pipes)"]
            LoopT["LoopbackTransport (Chunk splitting / Fault & disconnect simulation)"]
        end
    end

    subgraph Adapters["Pluggable Transport & Diagnostics Packages"]
        SerialPkg["SerialForge.SerialPort (BaseStream.ReadAsync, no DataReceived)"]
        TcpPkg["SerialForge.Tcp (TcpClient / RS232 & RS485 Ethernet gateways)"]
        DiagPkg["SerialForge.Diagnostics (RecordingByteTransport + JSONL capture/replay)"]
    end

    Driver --> Session
    Driver --> Polled
    Driver --> Util
    CLI --> FramingLayer
    CLI --> DiagPkg
    CLI --> SerialPkg

    Polled --> Session
    Session --> Matchers
    Session --> UnsolQ
    Session --> Dec
    Session --> Enc
    Session --> ITrans
    Dec --> Own
    Dec --> Util
    Enc --> Util

    StreamT -.->|"implements"| ITrans
    LoopT -.->|"implements"| ITrans
    SerialPkg -.->|"implements"| ITrans
    TcpPkg -.->|"implements"| ITrans
    DiagPkg -.->|"decorates"| ITrans
```

### Runtime TX / RX Concurrency & Frame Ownership Flow

```mermaid
flowchart LR
    subgraph TX["Concurrent TX Path"]
        Caller["RequestAsync / SendAsync / RequestRawAsync"]
        Encode["IFrameEncoder / CustomFrameEncoder (ArrayPool rent)"]
        TxGate["_txGate serialization + MinInterCommandDelayMs"]
        RegWaiter["Enqueue waiter in _waiters[FrameMatchKey] inside _txGate"]
        Write["IByteTransport.WriteAsync"]
    end

    subgraph Wire["UART / TCP / Loopback"]
        HW["Byte stream (fragmented / sticky / noise / disconnect)"]
    end

    subgraph RX["Single-Consumer RX Loop (RunRxLoopAsync)"]
        ReadLoop["ReadAsync + non-cancelling Task.WhenAny silence flush"]
        Decode["IFrameDecoder.Feed / TryFlushTimeout (PooledScratchBuffer)"]
        View["in FrameView (stack view, 0 heap allocation)"]
        Route{"Route decoded frame"}
        Anomaly["AnomalyDetected(in FrameView)"]
        Match["Matched waiter -> ToLease() completes Task"]
        Unsol["UnsolicitedFrameReceived(in FrameView) + BoundedFrameQueue"]
        Fault["EOF / IOException -> TransportDisconnectedException + Disconnected"]
    end

    Caller --> Encode --> TxGate --> RegWaiter --> Write --> HW
    HW --> ReadLoop
    ReadLoop -->|"bytesRead > 0"| Decode --> View --> Route
    ReadLoop -->|"bytesRead == 0 / IOException"| Fault
    Route -->|"!IsValid"| Anomaly
    Route -->|"Waiter found"| Match
    Route -->|"No waiter"| Unsol
```

---

## Quick Start

### 1. Length-Prefixed Binary MCU (`[AA 55][Len][Cmd][Seq][Payload][CRC16-Modbus]`)

```csharp
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using SerialForge.Core.Session;
using SerialForge.SerialPort;

var framing = new LengthPrefixedOptions
{
    SyncHeader = new byte[] { 0xAA, 0x55 },
    LengthFieldOffset = 2,
    LengthFieldSize = 1,
    LengthAdjustment = 3, // Len covers [Cmd, Seq, Payload..., CRC16]
    Checksum = ChecksumSpec.Crc16Modbus(startOffset: 2, targetOffset: -2)
};

using var transport = new SerialPortTransport("COM3", new SerialPortOptions { BaudRate = 115200 });
using var decoder = new LengthPrefixedFrameDecoder(framing);
using var session = new ProtocolSession(
    transport,
    decoder,
    new LengthPrefixedFrameEncoder(framing),
    FrameMatchers.ByCommandAndSequence(commandOffset: 3, sequenceOffset: 4));

var (tempC, status) = await session.RequestAsync(
    payload: new byte[] { 0x10, 0x07 },
    expectedKey: FrameMatchKey.FromCommandAndSequence(0x10, 0x07),
    decodeReader: (ref FrameReader r) =>
    {
        r.Skip(5); // AA 55 Len Cmd Seq
        return (TempC: r.ReadSingleLE(), Status: r.ReadUInt16LE());
    });
```

### 2. Escaped Delimiters (HDLC / SLIP / Custom Nibble-Mask)

Supports both distinct delimiters (`0xF0..0xFA`) and shared flags (`0x7E..0x7E` HDLC, `0xC0..0xC0` SLIP), including single-flag back-to-back frames (`7E [frame1] 7E [frame2] 7E`), `7D 7E` abort recovery, and `TEscapePolicy : struct` JIT inlining:

```csharp
using var hdlcDecoder = new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
    new HdlcXorEscapePolicy(),
    new DelimitedEscapeOptions
    {
        IncludeDelimiters = false,
        InterByteTimeoutMs = 200,
        Checksum = ChecksumSpec.Crc16CcittFalse(0, targetOffset: -2)
    });
```

### 3. Industrial Trigger + Status Polling with Fault Short-Circuit

```csharp
var outcome = await session
    .TriggerRaw(frameLength: 26, state: seq, static (in byte s, Span<byte> frame) =>
    {
        frame[0] = 0x55; frame[1] = s; frame[2] = 0x31;
        frame[25] = ChecksumAlgorithms.ComputeSum8(frame.Slice(1, 24));
    })
    .PollStatus(
        statusRequestFactory: poll => (BuildStatusRequest26B(seq: (byte)(10 + poll)), FrameMatchKey.FromCommandAndSequence(0x30, (byte)(10 + poll))),
        decodeStatus: static (in FrameView f) => (State: f.Frame[4], Sub: f.Frame[5]))
    .ConfirmWhen(static s => s.State == 0xBF && (s.Sub & 0x0F) == 1)
    .AbortWhen(static s => s.State == 0x32, static s => s.Sub)
    .ExecuteAsync(pollIntervalMs: 500, maxPollsPerAttempt: 10, maxAttempts: 3);

if (!outcome.Succeeded && outcome.AbortedByFault)
    throw new InvalidOperationException($"MCU fault: 0x{outcome.FaultCode:X2}");
```

### 4. Unsolicited Telemetry & Async Streaming (`net8.0`)

Frames that do not match an in-flight waiter route to `UnsolicitedFrameReceived` and a bounded ring queue with drop-oldest eviction (evicted `FrameLease` objects are disposed immediately so `ArrayPool<byte>` never leaks):

```csharp
await foreach (FrameLease lease in session.ReadAllUnsolicitedAsync(ct))
{
    using (lease)
    {
        var reader = lease.CreateReader();
        // Decode asynchronous sensor telemetry...
    }
}
```

---

## Built-in Framing Catalog

| Decoder / Encoder | Protocol Style | Key Capabilities |
| :--- | :--- | :--- |
| `LengthPrefixedFrameDecoder` / `Encoder` | `[Header][Len][Payload][CRC][Trailer]` | Optional multi-byte `SyncHeader` & `Trailer`, 1/2/4-byte LE/BE length, `LengthAdjustment`, automatic 1-byte sliding resync on `InvalidLength`, `InvalidTrailer`, or `ChecksumMismatch` |
| `DelimitedEscapeFrameDecoder<T>` / `Encoder<T>` | HDLC (`0x7E`), SLIP (`0xC0`), Nibble-mask, LookupTable | JIT-inlined `struct IEscapePolicy`, single/double shared-flag back-to-back frames, `7D 7E` abort recovery, `RawWire` + `Frame` preservation |
| `DelimiterFrameDecoder` / `Encoder` | ASCII `AT\r\n`, NMEA `$...\r\n`, binary start/end sequences | Arbitrary multi-byte `StartDelimiter` and `EndDelimiter` across 1-byte chunk splits, `IgnoreEmptyFrames` for `\r\nOK\r\n` AT responses, truncated-start recovery |
| `FixedLengthFrameDecoder` / `Encoder` | Fixed-size binary packets | Optional `SyncHeader`, checksum validation, sliding resync |
| `CobsFrameDecoder` / `Encoder` | Consistent Overhead Byte Stuffing | Zero-byte framing (`0x00` or custom delimiter), arbitrary payload lengths >254 bytes, `InvalidCobsEncoding` detection |
| `IdleGapFrameDecoder` | Inter-frame silence (Modbus RTU style) | Proactive timer flush inside `ProtocolSession` without waiting for trailing wire bytes (subject to OS user-mode timer resolution, ~15.6 ms on default Windows timers) |

## Checksums (`ChecksumAlgorithms` & `ChecksumSpec`)

Precomputed 256-entry lookup tables for `Crc8` (`0x07`), `Crc8Maxim` (`0x31`), `Crc16Modbus` (`0xA001`), `Crc16CcittFalse` (`0x1021`), `Crc16Xmodem` (`0x1021`), `Crc16Kermit` (`0x8408`), and `Crc32` (`0xEDB88320`), plus `Sum8`, `Xor8`, `TwosComplement8`, `Sum16`, and custom `FrameChecksumVerifier` delegates.

## Frame Ownership & Concurrency Guarantees

- **Zero-escape stack view (`FrameView`)**: Callbacks receive `in FrameView` (`readonly ref struct`), guaranteeing zero heap allocation on the decoder hot path.
- **Leak-free async promotion (`FrameLease`)**: Promoting a frame across `await` calls `FrameView.ToLease()`, returning a single-owner `sealed class : IDisposable` backed by `ArrayPool<byte>.Shared` (`Interlocked` dispose guard — immune to `struct` copy double-return corruption). When raw wire bytes equal decoded bytes, only one copy is stored.
- **Ordered TX & Waiter Registration**: Waiters register inside `_txGate` immediately before `WriteAsync` so FIFO waiter order always matches wire transmission order. Setting `SessionOptions.HalfDuplex = true` holds `_txGate` across the full request/response turn.
- **Overflow-Safe Clock**: `MonotonicClock` computes quotient/remainder over `Stopwatch.Frequency`, avoiding the 106-day `Int64` overflow on 1 GHz Linux clocks.

## Offline Capture Recording, Replay & CLI

Tap live traffic with `RecordingByteTransport` + `CaptureLogWriter`, then inspect or replay `.jsonl` logs offline via `serialforge`:

```bash
# Run all 4 protocol examples (LengthPrefixed MCU, Asymmetric Spectrometer, TCP+COBS, ASCII AT)
dotnet run --project examples/SerialForge.Examples -c Release

# Replay a noisy, fragmented, timed-out capture log
dotnet run --project src/SerialForge.Cli -c Release -- replay \
  --mode nibble --start F0 --end FA --esc F5 --timeout-ms 250 \
  --capture examples/captures/noisy-sticky-frames.jsonl

# Decode a raw LengthPrefixed + CRC16-Modbus hex dump
dotnet run --project src/SerialForge.Cli -c Release -- decode \
  --mode length-prefixed --header AA55 --len-offset 2 --len-size 1 --len-adj 3 \
  --checksum crc16-modbus:2::-2:little \
  --hex AA-55-05-10-01-2A-81-62

# Compute standard checksums
dotnet run --project src/SerialForge.Cli -c Release -- checksum --algo crc16-modbus --hex 313233343536373839

# Run full test suite
dotnet test SerialForge.sln -c Release
```

## License

[MIT](LICENSE)
