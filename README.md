<p align="center">
  <img src="https://raw.githubusercontent.com/DexterWoo/SerialForge/main/docs/assets/hero-banner.webp" alt="SerialForge — Zero-Dependency .NET Protocol Engine for Serial, TCP & Binary Streams" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/DexterWoo/SerialForge/actions/workflows/ci.yml"><img src="https://github.com/DexterWoo/SerialForge/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-2563eb.svg" alt="License: MIT" /></a>
  <img src="https://img.shields.io/badge/.NET-8.0%20%7C%20Standard%202.0-512bd4.svg" alt=".NET 8.0 | .NET Standard 2.0" />
  <img src="https://img.shields.io/badge/NativeAOT-Zero%20Reflection-059669.svg" alt="NativeAOT Ready" />
  <img src="https://img.shields.io/badge/Core%20Dependencies-0%20Packages-0891b2.svg" alt="Zero Dependencies" />
</p>

<p align="center">
  <strong>Stop rewriting byte-ring buffers, CRC lookup tables, and fragile <code>DataReceived</code> hacks for every UART device.</strong>
</p>

<p align="center">
  <a href="#why-serialforge">Why SerialForge</a> &bull;
  <a href="#layered-packages">Packages</a> &bull;
  <a href="#architecture">Architecture</a> &bull;
  <a href="#quick-start">Quick Start</a> &bull;
  <a href="#built-in-framing-catalog">Framers</a> &bull;
  <a href="#offline-capture-replay--cli">CLI & Replay</a>
</p>

---

**SerialForge** is a layered, NativeAOT-compatible `.NET 8` / `.NET Standard 2.0` protocol engine for serial ports, RS232/RS485-to-TCP gateways, and arbitrary byte streams. You declare your framing rules and payload layout; SerialForge handles **streaming reassembly**, **sliding resynchronization**, **checksum verification**, **half-duplex spacing**, **request correlation**, **unsolicited push streams**, and **hardware-free `.jsonl` capture replay**.

## Why SerialForge?

| Typical `SerialPort` Pain Point | How SerialForge Solves It |
| :--- | :--- |
| **Chunked & sticky RX reads** | Streaming `IFrameDecoder` state machines reassemble 1-byte splits, split back-to-back frames, and resync on noise. |
| **`DataReceived` thread-pool races** | Single-consumer `BaseStream.ReadAsync` loop eliminates out-of-order event races and partial buffer corruption. |
| **DTR auto-resetting attached MCUs** | `SerialPortOptions.DtrEnable` defaults to `false` so opening a port does not reboot your hardware. |
| **Per-frame GC & `ArrayPool` leaks** | Hot-path callbacks receive stack-only `in FrameView` (0 heap alloc); async callers promote via single-owner `FrameLease`. |
| **Untestable without physical cables** | `LoopbackTransport` (chunk splitting & fault injection) + `serialforge replay` test real captures in CI. |
| **NativeAOT / trimming breakage** | Zero runtime reflection across all libraries, examples, and the `serialforge` CLI (`PublishAot=true` verified in CI). |

---

## Layered Packages

| Package | Role | `net8.0` Dependencies | `netstandard2.0` Dependencies |
| :--- | :--- | :--- | :--- |
| **`SerialForge.Core`** | Framing state machines, `Span` readers/writers, CRCs, `ProtocolSession`, `PolledTransaction`, `LoopbackTransport`, `StreamByteTransport` | **0 external packages** | `System.Memory`, `System.Threading.Tasks.Extensions` |
| **`SerialForge.SerialPort`** | Async `BaseStream.ReadAsync` transport over `System.IO.Ports` | `SerialForge.Core`, `System.IO.Ports` | `SerialForge.Core`, `System.IO.Ports` |
| **`SerialForge.Tcp`** | `TcpClient` / `NetworkStream` transport for RS232/RS485 Ethernet gateways | `SerialForge.Core` | `SerialForge.Core` |
| **`SerialForge.Diagnostics`** | AOT-safe `.jsonl` capture writer/reader, `RecordingByteTransport`, frame JSON formatter | `SerialForge.Core` | `SerialForge.Core`, `System.Text.Json` |

> **Using `RJCP.SerialPortStream`, BLE GATT, or named pipes?** Wrap any `System.IO.Stream` in `new StreamByteTransport(stream)`.

---

## Architecture

### 1. Layered Package & Component Boundaries

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'fontFamily': 'ui-sans-serif, system-ui, -apple-system, Segoe UI, Roboto, sans-serif', 'lineColor': '#64748b'}}}%%
flowchart TB
    classDef app fill:#1e293b,stroke:#38bdf8,stroke-width:2px,color:#f8fafc
    classDef session fill:#172554,stroke:#60a5fa,stroke-width:1.5px,color:#eff6ff
    classDef framing fill:#064e3b,stroke:#34d399,stroke-width:1.5px,color:#ecfdf5
    classDef transport fill:#312e81,stroke:#818cf8,stroke-width:1.5px,color:#eef2ff
    classDef adapter fill:#451a03,stroke:#f59e0b,stroke-width:1.5px,color:#fffbeb

    subgraph App["Application & Tooling"]
        direction LR
        Driver["Your Device Driver<br/>(DTO + FrameReader / FrameWriter)"]:::app
        CLI["SerialForge.Cli<br/>(ports / checksum / decode / replay)"]:::app
    end

    subgraph Core["SerialForge.Core  —  0 External Dependencies on net8.0"]
        direction TB
        subgraph SessionLayer["Session & Transaction Engine"]
            direction LR
            Session["ProtocolSession<br/>(Half-Duplex + Spacing + Waiters)"]:::session
            Polled["PolledTransactionBuilder<br/>(Trigger -> Poll -> Confirm / Abort)"]:::session
            Matchers["FrameMatchers & BoundedFrameQueue<br/>(Command/Seq + Drop-Oldest Ring)"]:::session
        end

        subgraph FramingLayer["Zero-Copy Framing & Binary Primitives"]
            direction LR
            Dec["IFrameDecoder / IFrameEncoder<br/>(LengthPrefixed / HDLC / SLIP / COBS / IdleGap)"]:::framing
            Own["FrameView (stack ref struct)<br/>-> FrameLease (single-owner ArrayPool)"]:::framing
            Util["FrameReader / FrameWriter<br/>ChecksumAlgorithms (256-LUT) / MonotonicClock"]:::framing
        end

        subgraph Contract["Pull-Based Async Transport Contract"]
            direction LR
            ITrans["IByteTransport<br/>(ReadAsync / WriteAsync)"]:::transport
            StreamT["StreamByteTransport<br/>(Any Stream / Pipes)"]:::transport
            LoopT["LoopbackTransport<br/>(Chunking & Fault Simulation)"]:::transport
        end
    end

    subgraph Adapters["Pluggable Transports & Diagnostics"]
        direction LR
        SerialPkg["SerialForge.SerialPort<br/>(BaseStream.ReadAsync)"]:::adapter
        TcpPkg["SerialForge.Tcp<br/>(Ethernet Gateways)"]:::adapter
        DiagPkg["SerialForge.Diagnostics<br/>(RecordingTap + JSONL Replay)"]:::adapter
    end

    Driver --> Session
    Driver --> Polled
    Driver --> Util
    CLI --> FramingLayer
    CLI --> DiagPkg
    CLI --> SerialPkg

    Polled --> Session
    Session --> Matchers
    Session --> Dec
    Session --> ITrans
    Dec --> Own
    Dec --> Util

    StreamT -.->|implements| ITrans
    LoopT -.->|implements| ITrans
    SerialPkg -.->|implements| ITrans
    TcpPkg -.->|implements| ITrans
    DiagPkg -.->|decorates| ITrans
```

### 2. Runtime TX / RX Concurrency & Ownership Flow

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'fontFamily': 'ui-sans-serif, system-ui, -apple-system, Segoe UI, Roboto, sans-serif', 'lineColor': '#64748b'}}}%%
flowchart LR
    classDef tx fill:#1e3a8a,stroke:#60a5fa,stroke-width:1.5px,color:#eff6ff
    classDef wire fill:#334155,stroke:#94a3b8,stroke-width:1.5px,color:#f8fafc
    classDef rx fill:#065f46,stroke:#34d399,stroke-width:1.5px,color:#ecfdf5
    classDef route fill:#4c1d95,stroke:#a78bfa,stroke-width:1.5px,color:#f5f3ff
    classDef warn fill:#7f1d1d,stroke:#f87171,stroke-width:1.5px,color:#fef2f2

    subgraph TX["Concurrent TX Path"]
        Caller["RequestAsync / SendAsync"]:::tx
        TxGate["_txGate + MinInterCommandDelayMs<br/>+ EnqueueWaiter(FrameMatchKey)"]:::tx
        Write["WriteAsync(wireBytes)"]:::tx
    end

    Wire["UART / TCP / Loopback<br/>(fragmented, sticky, noisy)"]:::wire

    subgraph RX["Single-Consumer RX Loop"]
        Read["ReadAsync + Silence Timer"]:::rx
        Feed["IFrameDecoder.Feed()<br/>(PooledScratchBuffer)"]:::rx
        View["in FrameView<br/>(stack-only, 0 alloc)"]:::rx
    end

    subgraph Dispatch["Serialized Dispatch (_dispatchGate)"]
        Route{"Route Frame"}:::route
        Match["Matched Waiter<br/>ToLease() -> Task"]:::tx
        Unsol["Unsolicited Event +<br/>BoundedFrameQueue"]:::rx
        Anom["AnomalyDetected<br/>or TransportDisconnected"]:::warn
    end

    Caller --> TxGate --> Write --> Wire
    Wire --> Read --> Feed --> View --> Route
    Route -->|"Key matched"| Match
    Route -->|"No waiter"| Unsol
    Route -->|"!IsValid / EOF"| Anom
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

### 2. Escaped Delimiters (`HDLC` / `SLIP` / `Nibble-Mask`)

Handles distinct delimiters (`0xF0..0xFA`), shared flags (`0x7E..0x7E` HDLC, `0xC0..0xC0` SLIP), single-flag back-to-back frames (`7E [f1] 7E [f2] 7E`), `7D 7E` abort recovery, and `struct TEscapePolicy` JIT inlining:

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
        statusRequestFactory: poll => (
            BuildStatusRequest26B(seq: (byte)(10 + poll)),
            FrameMatchKey.FromCommandAndSequence(0x30, (byte)(10 + poll))),
        decodeStatus: static (in FrameView f) => (State: f.Frame[4], Sub: f.Frame[5]))
    .ConfirmWhen(static s => s.State == 0xBF && (s.Sub & 0x0F) == 1)
    .AbortWhen(static s => s.State == 0x32, static s => s.Sub)
    .ExecuteAsync(pollIntervalMs: 500, maxPollsPerAttempt: 10, maxAttempts: 3);

if (!outcome.Succeeded && outcome.AbortedByFault)
    throw new InvalidOperationException($"MCU fault: 0x{outcome.FaultCode:X2}");
```

### 4. Unsolicited Telemetry Stream (`net8.0`)

Unmatched valid frames route to `UnsolicitedFrameReceived` and a bounded ring queue with drop-oldest eviction (evicted `FrameLease` objects are disposed immediately so `ArrayPool<byte>` never leaks):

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
| `LengthPrefixedFrameDecoder` / `Encoder` | `[Header][Len][Payload][CRC][Trailer]` | Optional multi-byte `SyncHeader` & `Trailer`, 1/2/4-byte LE/BE length, `LengthAdjustment`, 1-byte sliding resync on `InvalidLength`, `InvalidTrailer`, or `ChecksumMismatch` |
| `DelimitedEscapeFrameDecoder<T>` / `Encoder<T>` | HDLC (`0x7E`), SLIP (`0xC0`), Nibble-mask, LookupTable | JIT-inlined `struct IEscapePolicy`, single/double shared-flag back-to-back frames, `7D 7E` abort recovery, `RawWire` + `Frame` preservation |
| `DelimiterFrameDecoder` / `Encoder` | ASCII `AT\r\n`, NMEA `$...\r\n`, binary delimiters | Arbitrary multi-byte `StartDelimiter` / `EndDelimiter` across 1-byte splits, `IgnoreEmptyFrames` for `\r\nOK\r\n`, truncated-start recovery |
| `FixedLengthFrameDecoder` / `Encoder` | Fixed-size binary packets | Optional `SyncHeader`, checksum validation, sliding resync |
| `CobsFrameDecoder` / `Encoder` | Consistent Overhead Byte Stuffing | Zero-byte framing (`0x00` or custom delimiter), arbitrary payload lengths >254 bytes, `InvalidCobsEncoding` detection |
| `IdleGapFrameDecoder` | Inter-frame silence (Modbus RTU style) | Proactive timer flush inside `ProtocolSession` without waiting for trailing bytes (subject to OS user-mode timer resolution, ~15.6 ms on default Windows timers) |

## Checksums (`ChecksumAlgorithms` & `ChecksumSpec`)

Precomputed 256-entry lookup tables for `Crc8` (`0x07`), `Crc8Maxim` (`0x31`), `Crc16Modbus` (`0xA001`), `Crc16CcittFalse` (`0x1021`), `Crc16Xmodem` (`0x1021`), `Crc16Kermit` (`0x8408`), and `Crc32` (`0xEDB88320`), plus `Sum8`, `Xor8`, `TwosComplement8`, `Sum16`, and custom `FrameChecksumVerifier` delegates.

---

## Engineering & Concurrency Guarantees

- **Zero-escape stack view (`FrameView`)**: Callbacks receive `in FrameView` (`readonly ref struct`), guaranteeing zero heap allocation on the decoder hot path.
- **Single-owner async lease (`FrameLease`)**: Promoting a frame across `await` calls `FrameView.ToLease()`, returning a `sealed class : IDisposable` backed by `ArrayPool<byte>.Shared` (`Interlocked` dispose guard — immune to struct copy double-return bugs).
- **Safe shutdown & buffer lifetimes**: Pending `ReadAsync` buffers are only returned to `ArrayPool` once the underlying read completes, preventing use-after-free on uncooperative drivers; callback-initiated `Dispose()` never deadlocks on `_rxLoopTask`.
- **Ordered TX, spacing & dispatch**: Waiters register inside `_txGate` after `MinInterCommandDelayMs` and right before `WriteAsync`; `_dispatchGate` serializes frame completion and unsolicited queue ordering; `CallbackException` isolates user handler errors.
- **Overflow-safe clock**: `MonotonicClock` uses quotient/remainder arithmetic over `Stopwatch.Frequency` to avoid 106-day `Int64` overflow on 1 GHz Linux clocks.

---

## Offline Capture, Replay & CLI

Tap live traffic with `RecordingByteTransport` + `CaptureLogWriter`, then inspect or replay `.jsonl` logs offline with `serialforge`:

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

# Run full test suite (net8.0 + net48 on Windows)
dotnet test SerialForge.sln -c Release
```

## License

[MIT](LICENSE)
