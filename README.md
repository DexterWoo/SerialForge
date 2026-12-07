<p align="center">
  <img src="https://raw.githubusercontent.com/DexterWoo/SerialForge/main/docs/assets/hero-banner.webp" alt="SerialForge — Zero-Dependency .NET Protocol Engine for Serial, TCP & Binary Streams" width="100%" />
</p>

<p align="center">
  <a href="https://github.com/DexterWoo/SerialForge/actions/workflows/ci.yml"><img src="https://github.com/DexterWoo/SerialForge/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-2563eb.svg" alt="License: MIT" /></a>
  <img src="https://img.shields.io/badge/.NET-8.0%20%7C%20Std%202.0%20%7C%204.6.2%20%7C%204.0%20(XP)-512bd4.svg" alt=".NET 8.0 | Standard 2.0 | Framework 4.6.2 | Framework 4.0 (XP)" />
  <img src="https://img.shields.io/badge/NativeAOT-Zero%20Reflection-059669.svg" alt="NativeAOT Ready" />
  <img src="https://img.shields.io/badge/Core%20Dependencies-0%20Packages-0891b2.svg" alt="Zero Dependencies" />
</p>

<p align="center">
  <strong>The <code>HttpClient</code>-style protocol engine for serial ports, RS485, and binary byte streams in .NET.</strong><br/>
  Turns fragmented, noisy wire bytes into clean frames, typed requests, multi-line replies, and hardware-free replay — from <strong>Windows XP (.NET 4.0)</strong> to <strong>.NET 8 NativeAOT</strong>.
</p>

<p align="center">
  <a href="#why-not-just-write-200-lines-on-serialport">Why SerialForge</a> &bull;
  <a href="#architecture">Architecture</a> &bull;
  <a href="#batteries-included">What's Included</a> &bull;
  <a href="#quick-start">Quick Start</a> &bull;
  <a href="#built-to-extend">Extensibility</a> &bull;
  <a href="docs/MIGRATION.md">Migration Guide</a>
</p>

---

## Why Not Just Write 200 Lines on `SerialPort`?

Every hardware team starts with *"it's just two threads and a `List<byte>` buffer"*. Production breaks those 200 lines in four predictable ways:

1. **The wire never delivers clean frames** — USB-UART drivers hand you 1-byte fragments, 2.5 sticky frames glued together, power-on noise that mimics your sync header with length `0xFF`, and mid-frame cable pulls that invert HDLC flag phase. SerialForge ships **6 streaming framing state machines** with sliding resync, CRC checks, and silence-timeout recovery built in.
2. **Real protocols aren't all 1:1 request-reply** — Some devices stream non-stop (GPS, scales, scanners); some mix unsolicited alarms with commands; AT modems return 10 lines before `OK`; RS485 buses crash if two callers write without half-duplex spacing; industrial instruments require trigger -> poll -> fault short-circuit. SerialForge handles **all four interaction models** out of the box without crosstalk.
3. **Production bugs happen 1,000 km away** — Wrap `SerialPortTransport` in `RecordingByteTransport`, let the field site send you a `.jsonl` capture log, and replay the exact millisecond fragmentation and timeout bugs on your desk (or in CI) with `serialforge replay` — zero cables required.
4. **One library from Windows XP industrial PCs to modern .NET 8 NativeAOT** — `SerialForge.Core` has **0 external NuGet dependencies** on both `net8.0` and `net40` (Windows XP, no `Microsoft.Bcl.Async` required), plus full `net462` and `netstandard2.0` targets with compile-time migration hints (`SFMIG001`–`SFMIG107`).

---

## Architecture

One clean mental model: **3 layers, zero coupling between protocol logic and wire transport.**

```mermaid
%%{init: {'theme': 'base', 'themeVariables': {'fontFamily': 'ui-sans-serif, system-ui, -apple-system, Segoe UI, Roboto, sans-serif', 'lineColor': '#64748b'}}}%%
flowchart TB
    classDef app fill:#0f172a,stroke:#38bdf8,stroke-width:2px,color:#f8fafc
    classDef engine fill:#172554,stroke:#60a5fa,stroke-width:1.5px,color:#eff6ff
    classDef framing fill:#064e3b,stroke:#34d399,stroke-width:1.5px,color:#ecfdf5
    classDef transport fill:#451a03,stroke:#f59e0b,stroke-width:1.5px,color:#fffbeb

    App["Your Application / Device Driver<br/>RequestAsync  |  RequestUntilAsync (1-to-N)  |  FrameReceived (Push Stream)  |  Trigger().PollStatus()"]:::app

    subgraph Core["SerialForge.Core  (0 External Deps on net8.0 & net40)"]
        direction TB
        Session["ProtocolSession<br/>TX Serialization + Half-Duplex Spacing + Key/Predicate/Batch Routing + Unsolicited Queue"]:::engine
        Framing["Streaming Framing State Machines + Checksums<br/>LengthPrefixed  |  HDLC / SLIP / Nibble Escape  |  Delimiter  |  FixedLength  |  COBS  |  IdleGap + 11 CRCs"]:::framing
        Session <--> Framing
    end

    subgraph Transports["Pluggable IByteTransport  (Swap in 1 Line, Zero Protocol Code Changes)"]
        direction LR
        T1["SerialPortTransport<br/>COM / ttyUSB (XP to .NET 8)"]:::transport
        T2["TcpByteTransport<br/>RS232/RS485 Gateways"]:::transport
        T3["StreamByteTransport<br/>Any Stream / BLE / Pipes"]:::transport
        T4["Loopback & Recording<br/>Unit Tests + JSONL Replay"]:::transport
    end

    App <--> Session
    Framing <--> T1
    Framing <--> T2
    Framing <--> T3
    Framing <--> T4
```

---

## Batteries Included

| Capability | Count | Built-in Out of the Box |
| :--- | :---: | :--- |
| **Streaming Framers** | **6** | `LengthPrefixed` (sync header, 1/2/4B LE/BE length, adjustment, fixed trailer, sliding resync), `DelimitedEscape<T>`, `Delimiter` (multi-byte / AT `\r\n` + `IgnoreEmptyFrames`), `FixedLength`, `COBS`, `IdleGap` (Modbus RTU silence) |
| **Escape Policies (`IEscapePolicy`)** | **4** | `HdlcXor` (`7E`/`7D`, shared-flag back-to-back & `7D 7E` abort), `Slip` (`C0`/`DB`), `NibbleMask`, `LookupTable` — value-type generics for JIT inlining |
| **Checksums & CRCs** | **11** | `Crc8`, `Crc8Maxim`, `Crc16Modbus`, `Crc16CcittFalse`, `Crc16Xmodem`, `Crc16Kermit`, `Crc32` (256-entry LUTs), plus `Sum8`, `Xor8`, `TwosComplement8`, `Sum16` with negative tail offsets (`ChecksumSpec`) |
| **Interaction Models** | **5** | **Pure Stream** (`FrameReceived`), **Fire-and-Forget** (`Send`), **1-to-1 Keyed** (`FrameMatchers`: 6 built-ins), **1-to-1 Predicate** (`FramePredicate`), **1-to-N Multi-Frame** (`RequestUntil` -> `FrameBatch`) + **Polled Transactions** |
| **Transports & Decorators** | **5** | `SerialPortTransport`, `TcpByteTransport`, `StreamByteTransport`, `LoopbackTransport`, `RecordingByteTransport` |
| **Target Frameworks** | **4** | `net8.0` (NativeAOT), `netstandard2.0`, `net462` (.NET 4.6.2–4.8.1), `net40` (**Windows XP**, 0 external deps) |
| **Diagnostics CLI (`serialforge`)** | **4** | NativeAOT commands: `ports`, `checksum`, `decode`, `replay` (`.jsonl` millisecond-accurate offline replay) |

---

## Quick Start

### 1. 1-to-1 Binary MCU (`[AA 55][Len][Cmd][Seq][Payload][CRC16-Modbus]`)

```csharp
var framing = new LengthPrefixedOptions
{
    SyncHeader = new byte[] { 0xAA, 0x55 },
    LengthFieldOffset = 2,
    LengthFieldSize = 1,
    LengthAdjustment = 3,
    Checksum = ChecksumSpec.Crc16Modbus(startOffset: 2, targetOffset: -2)
};

using var transport = new SerialPortTransport("COM3", new SerialPortOptions { BaudRate = 115200 });
using var session = new ProtocolSession(
    transport,
    new LengthPrefixedFrameDecoder(framing),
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

### 2. Pure Push / Streaming Devices (No Request-Response Needed)

For GPS (NMEA), barcode scanners, scales, or custom state machines, use `ProtocolSession` as a pure framing & transport pipeline with `FrameReceived` (zero heap allocation on the callback):

```csharp
using var session = new ProtocolSession(
    new SerialPortTransport("COM4"),
    new DelimiterFrameDecoder(new DelimiterFrameOptions { EndDelimiter = "\r\n"u8.ToArray(), IgnoreEmptyFrames = true }));

session.FrameReceived += (in FrameView frame) =>
{
    string sentence = BinarySpanPrimitives.ReadAscii(frame.Frame);
    // Process every valid frame immediately, or consume via ReadAllUnsolicitedAsync(ct)
};

await session.StartAsync(ct);
```

### 3. 1-to-N Multi-Line Replies & Per-Request Predicates (AT Modems / Paginated Dumps)

Collect multiple frames until a terminal frame (`OK` / `ERROR` / `EOF`) arrives while letting unrelated URCs (`+RING`) pass straight through to `UnsolicitedFrameReceived`:

```csharp
List<string> scanLines = await session.RequestUntilAsync(
    payload: Encoding.ASCII.GetBytes("AT+CWLAP"),
    match: static (in FrameView f) => !BinarySpanPrimitives.ReadAscii(f.Frame).StartsWith("+RING"),
    isTerminal: static (in FrameView f) =>
    {
        string text = BinarySpanPrimitives.ReadAscii(f.Frame);
        return text == "OK" || text == "ERROR";
    },
    decodeItem: static (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame),
    maxFrames: 64,
    timeoutMs: 5000);
```

### 4. Industrial Trigger -> Poll -> Fault Short-Circuit

```csharp
var outcome = await session
    .TriggerRaw(frameLength: 26, state: seq, static (in byte s, Span<byte> frame) =>
    {
        frame[0] = 0x55; frame[1] = s; frame[2] = 0x31;
        frame[25] = ChecksumAlgorithms.ComputeSum8(frame.Slice(1, 24));
    })
    .PollStatus(
        statusRequestFactory: poll => new StatusPollRequest(
            BuildStatusRequest26B(seq: (byte)(10 + poll)),
            FrameMatchKey.FromCommandAndSequence(0x30, (byte)(10 + poll))),
        decodeStatus: static (in FrameView f) => (State: f.Frame[4], Sub: f.Frame[5]))
    .ConfirmWhen(static s => s.State == 0xBF && (s.Sub & 0x0F) == 1)
    .AbortWhen(static s => s.State == 0x32, static s => s.Sub)
    .ExecuteAsync(pollIntervalMs: 500, maxPollsPerAttempt: 10, maxAttempts: 3);
```

### 5. Legacy Windows XP (`.NET Framework 4.0`, 0 External Packages)

Zero `Microsoft.Bcl.Async`, zero `app.config` redirects, XP-safe event-signaled `SerialPortTransport`:

```csharp
using var transport = new SerialPortTransport("COM1", new SerialPortOptions { BaudRate = 115200 });
using var decoder = new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
    new NibbleMaskEscapePolicy(0xF0, 0xFA, 0xF5),
    new DelimitedEscapeOptions { IncludeDelimiters = true, InterByteTimeoutMs = 300 });

using var session = new ProtocolSession(transport, decoder, matcher: FrameMatchers.ByByte(2));
session.Start();

ushort reading = session.Request(
    payload: new byte[] { 0x35 },
    expectedKey: FrameMatchKey.FromByte(0x35),
    decodeReader: (ref FrameReader r) => { r.Skip(3); return r.ReadUInt16LE(); },
    timeoutMs: 3000);
```

---

## Built to Extend (6 Orthogonal Plug-in Points)

Never get locked in when a proprietary device breaks the rules. Replace only the slot you need — keep everything else:

1. **Custom Transport (`IByteTransport` / `StreamByteTransport`)** — Plug in `RJCP.SerialPortStream`, BLE GATT, USB HID, or named pipes via `new StreamByteTransport(stream)`, or decorate any transport for logging/throttling like `RecordingByteTransport`.
2. **Custom Wire Framing (`IFrameDecoder` / `IFrameEncoder`)** — Implement `Feed / TryFlushTimeout / Reset` and plug straight into `ProtocolSession` to inherit timeouts, half-duplex spacing, correlation, and replay.
3. **Custom Escape Rules (`readonly struct : IEscapePolicy`)** — Plug vendor-specific byte-stuffing tables into `DelimitedEscapeFrameDecoder<T>` with full JIT inlining.
4. **Custom Checksum (`FrameChecksumVerifier`)** — Pass `(ReadOnlySpan<byte> frame) => bool` into any decoder for proprietary salted CRCs or multi-byte checks.
5. **Custom Correlation (`FrameKeyExtractor` or `FramePredicate`)** — Use O(1) `FrameMatchers.Custom(...)` globally or pass a per-request `FramePredicate` for ad-hoc matching.
6. **Asymmetric TX/RX (`RequestRawAsync` / `TriggerRaw`)** — Send one wire format (e.g. fixed 26-byte commands) while decoding a completely different RX format (e.g. escaped variable-length frames).

---

## Layered NuGet Packages & Cross-Target Support

| Package | Purpose | `net8.0` Deps | `net40` (XP) Deps | `net462` / `netstandard2.0` Deps |
| :--- | :--- | :--- | :--- | :--- |
| **`SerialForge.Core`** | Framers, `Span`/`ByteSlice` readers, 11 CRCs, `ProtocolSession`, `PolledTransaction`, `LoopbackTransport`, `StreamByteTransport` | **0** | **0** | `System.Memory`, `System.Threading.Tasks.Extensions` (+ `ValueTuple` on `net462`) |
| **`SerialForge.SerialPort`** | `BaseStream.ReadAsync` (`net462+`/`net8.0`); XP-safe event-signaled pull loop (`net40`); safe `DtrEnable = false` default | `Core`, `System.IO.Ports` | `Core` (**0 external**) | `Core` (+ `System.IO.Ports` on `netstandard2.0`) |
| **`SerialForge.Tcp`** | `TcpClient` / `NetworkStream` transport for RS232/RS485 Ethernet gateways | `Core` | `Core` | `Core` |
| **`SerialForge.Diagnostics`** | AOT-safe & zero-dep (`net40`) `.jsonl` capture writer/reader, `RecordingByteTransport`, frame JSON formatter | `Core` | `Core` | `Core`, `System.Text.Json` |

> **Upgrading from `net40` to `net8.0` (or vice versa)?** SerialForge includes hidden compile-time migration diagnostics (`SFMIG001`–`SFMIG107`) that point directly to the exact replacement in **[docs/MIGRATION.md](docs/MIGRATION.md)**.

---

<details>
<summary><strong>Under the Hood: Production Concurrency & Memory Safety Guarantees</strong></summary>

- **Zero-alloc hot path + leak-free leases**: Callbacks receive `in FrameView` (stack-confined `readonly ref struct` on `net462+`/`net8.0`); async promotion returns a single-owner `FrameLease` (`ArrayPool<byte>.Shared` + `Interlocked` dispose guard). Multi-frame `RequestUntil` returns a disposable `FrameBatch` and automatically disposes partial frames on timeout, cancellation, or disconnect.
- **No `SerialPort.DataReceived` races**: Modern targets use a single-consumer `BaseStream.ReadAsync` loop; `net40` uses a single dedicated RX thread where `DataReceived` only signals an `AutoResetEvent` (avoiding both thread-pool races and Windows XP `BeginRead` stalls).
- **Safe shutdown & buffer lifetime**: Pending `ReadAsync` buffers are only returned to `ArrayPool` once the underlying read completes; callback-initiated `Dispose()` never deadlocks on the RX loop; `CallbackException` isolates user handler errors.
- **Deterministic ordering**: `MinInterCommandDelayMs` completes inside `_txGate` before registering waiters so late stale frames never hijack unsent requests; `_dispatchGate` serializes frame delivery across RX and concurrent `FlushStaleRx()`.
- **Overflow-safe clock**: `MonotonicClock` uses quotient/remainder arithmetic over `Stopwatch.Frequency` to avoid 106-day `Int64` overflow on 1 GHz Linux clocks.

</details>

---

## Offline Capture, Replay & CLI

```bash
# Run all 4 protocol examples
dotnet run --project examples/SerialForge.Examples -c Release

# Replay a noisy, fragmented, timed-out capture log offline (zero hardware)
dotnet run --project src/SerialForge.Cli -c Release -- replay \
  --mode nibble --start F0 --end FA --esc F5 --timeout-ms 250 \
  --capture examples/captures/noisy-sticky-frames.jsonl

# Decode a LengthPrefixed + CRC16-Modbus hex dump
dotnet run --project src/SerialForge.Cli -c Release -- decode \
  --mode length-prefixed --header AA55 --len-offset 2 --len-size 1 --len-adj 3 \
  --checksum crc16-modbus:2::-2:little \
  --hex AA-55-05-10-01-2A-81-62

# Compute standard checksums
dotnet run --project src/SerialForge.Cli -c Release -- checksum --algo crc16-modbus --hex 313233343536373839

# Run full test suite (net8.0 + net48 xUnit, plus net40 runtime harness on Windows)
dotnet test SerialForge.sln -c Release
```

## License

[MIT](LICENSE)
