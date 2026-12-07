# SerialForge Migration & Cross-Target Guide

SerialForge targets four frameworks from the same NuGet packages:

| Target Framework | Typical Runtime | API Surface | External Dependencies (`Core`) |
| :--- | :--- | :--- | :--- |
| **`net8.0`** | .NET 8 / 9 / 10 (Linux, Windows, macOS, NativeAOT) | `Span<byte>` + `async`/`await` + `ValueTask` + `IAsyncEnumerable` | **0** |
| **`netstandard2.0`** | .NET Core 2.0–3.1, .NET 5–7, Unity, Mono | `Span<byte>` + `async`/`await` + `ValueTask` | `System.Memory`, `System.Threading.Tasks.Extensions` |
| **`net462`** | .NET Framework 4.6.2 – 4.8.1 | `Span<byte>` + `async`/`await` + `ValueTask` | `System.Memory`, `System.Threading.Tasks.Extensions`, `System.ValueTuple` |
| **`net40`** | **Windows XP SP3 / .NET Framework 4.0 – 4.6.1** | `ByteSlice` + synchronous blocking + pure .NET 4.0 `Task<T>` | **0** (no `Microsoft.Bcl.Async` required) |

> **Automatic In-IDE Migration Diagnostics (`SFMIG001`–`SFMIG107`)**:
> When you move code between `net40` and `net462+`/`net8.0`, SerialForge emits targeted compiler diagnostics with clickable links straight to the exact section below instead of generic `CS1061` "method not found" errors. These stubs are hidden from normal IntelliSense via `[EditorBrowsable(EditorBrowsableState.Never)]`.

---

## 1. Quick Side-by-Side API Diff (`net40` vs `net462+` / `net8.0`)

All **6 framing decoders**, **5 encoders**, **4 escape policies**, **11 checksum algorithms**, `FrameReader`, `FrameWriter`, `FrameView`, `FrameLease`, `FrameBatch`, `HexCodec`, `FrameMatchers`, `FrameMatchKey`, `StatusPollRequest`, `SessionOptions`, `SessionMetrics`, `SerialPortOptions`, `TcpTransportOptions`, and all 5 session events (`FrameReceived`, `UnsolicitedFrameReceived`, `AnomalyDetected`, `Disconnected`, `CallbackException`) are **identical across all 4 targets**.

Only the session/transport execution methods differ because `.NET Framework 4.0` lacks `ValueTask`, `Span<T>`, and BCL `async/await` builders:

| Operation | `net40` (Windows XP) | `net462` / `netstandard2.0` / `net8.0` | Diagnostic |
| :--- | :--- | :--- | :--- |
| Start session | `session.Start()` | `await session.StartAsync(ct)` | `SFMIG001` / `SFMIG101` |
| Fire-and-forget send | `session.Send(bytes)` / `SendRaw(...)` | `await session.SendAsync(bytes, ct)` / `SendRawAsync(...)` | `SFMIG002` / `SFMIG102` |
| 1-to-1 request | `session.Request(...)` / `RequestRaw(...)` / `RequestAsync(...)` | `await session.RequestAsync(...)` / `RequestRawAsync(...)` | `SFMIG003` / `SFMIG103` |
| 1-to-N multi-frame | `session.RequestUntil(...)` | `await session.RequestUntilAsync(...)` | `SFMIG004` / `SFMIG104` |
| Read unsolicited queue | `session.TryReadUnsolicited(out var f, ms)` | `await session.ReadUnsolicitedFrameAsync(ct)` / `ReadAllUnsolicitedAsync(ct)` | `SFMIG005` / `SFMIG105` |
| Polled transaction | `builder.Execute(...)` | `await builder.ExecuteAsync(...)` | `SFMIG006` / `SFMIG106` |
| Transport lifecycle | `transport.Open()` / `Close()` | `await transport.OpenAsync(ct)` / `CloseAsync(ct)` | `SFMIG007` / `SFMIG107` |
| Byte slice type | `ReadOnlyByteSlice` / `ByteSlice` (`byte[]` implicit) | `ReadOnlySpan<byte>` / `Span<byte>` | — |

---

## 2. Diagnostic Reference (`net40` -> `net462+` / `net8.0`)

### SFMIG001

Replace `session.Start()` with `await session.StartAsync(cancellationToken)`:

```csharp
// Before (net40)
session.Start();

// After (net462+ / net8.0)
await session.StartAsync(ct);
```

### SFMIG002

Replace `session.Send(...)` / `session.SendRaw(...)` with `await session.SendAsync(...)` / `await session.SendRawAsync(...)`:

```csharp
// Before (net40)
session.Send(payload);

// After (net462+ / net8.0)
await session.SendAsync(payload, ct);
```

### SFMIG003

Replace synchronous `Request` / `RequestLease` / `RequestRaw` with their `async` counterparts:

```csharp
// Before (net40)
var value = session.Request(payload, key, (ref FrameReader r) => r.ReadUInt16LE(), timeoutMs: 2000);

// After (net462+ / net8.0)
var value = await session.RequestAsync(payload, key, (ref FrameReader r) => r.ReadUInt16LE(), timeoutMs: 2000, ct);
```

### SFMIG004

Replace `session.RequestUntil(...)` with `await session.RequestUntilAsync(...)`:

```csharp
// Before (net40)
var lines = session.RequestUntil(cmd, match, isTerminal, (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame));

// After (net462+ / net8.0)
var lines = await session.RequestUntilAsync(cmd, match, isTerminal, (in FrameView f) => BinarySpanPrimitives.ReadAscii(f.Frame));
```

### SFMIG005

Replace `TryReadUnsolicited` polling with async queue consumption:

```csharp
// Before (net40)
if (session.TryReadUnsolicited(out FrameLease? lease, timeoutMs: 1000))
    using (lease!) { Handle(lease.FrameSpan); }

// After (net8.0)
await foreach (FrameLease lease in session.ReadAllUnsolicitedAsync(ct))
    using (lease) { Handle(lease.FrameSpan); }

// After (net462 / netstandard2.0)
using FrameLease lease = await session.ReadUnsolicitedFrameAsync(ct);
Handle(lease.FrameSpan);
```

### SFMIG006

Replace `builder.Execute(...)` with `await builder.ExecuteAsync(...)`:

```csharp
// Before (net40)
var result = session.Trigger(cmd).PollStatus(...).ConfirmWhen(...).Execute(pollIntervalMs: 250);

// After (net462+ / net8.0)
var result = await session.Trigger(cmd).PollStatus(...).ConfirmWhen(...).ExecuteAsync(pollIntervalMs: 250, cancellationToken: ct);
```

### SFMIG007

Replace `transport.Open()` / `transport.Close()` with `await transport.OpenAsync(ct)` / `await transport.CloseAsync(ct)`.

---

## 3. Diagnostic Reference (`net8.0` -> `net40` Windows XP)

### SFMIG101

Use `session.Start()` instead of `StartAsync(...)`.

### SFMIG102

Use `session.Send(payload)` / `session.SendRaw(...)` instead of `SendAsync` / `SendRawAsync`.

### SFMIG103

Use `session.RequestRaw(...)` synchronously on `net40` (or wrap in `Task.Factory.StartNew(...)` if calling from a UI thread). For encoded payloads, `session.RequestAsync(...)` and `session.RequestLeaseAsync(...)` are available natively on `net40` using pure .NET 4.0 `Task<T>` with zero `Microsoft.Bcl.Async` dependency.

### SFMIG104

Use `session.RequestUntil(...)` synchronously on `net40`.

### SFMIG105

Use `session.TryReadUnsolicited(out var lease, timeoutMs)` in a worker thread, or subscribe directly to `session.FrameReceived` / `session.UnsolicitedFrameReceived`.

### SFMIG106

Use `builder.Execute(...)` instead of `ExecuteAsync(...)`. Note that `new StatusPollRequest(payload, key)` works identically on both `net40` and `net8.0`.

### SFMIG107

Use `transport.Open()` and `transport.Close()` instead of `OpenAsync` / `CloseAsync`.

---

## 4. Migrating Legacy `SerialPort.DataReceived` Code to SerialForge

| Legacy Pattern | Direct SerialForge Replacement |
| :--- | :--- |
| `port.DataReceived += ...` + manual `List<byte>` buffer | Pick a built-in `IFrameDecoder` (`LengthPrefixed`, `DelimitedEscape`, `Delimiter`, `FixedLength`, `COBS`, `IdleGap`) |
| Manual `Thread` read loop + `Thread` write loop + `Thread.Sleep(100)` | `new ProtocolSession(transport, decoder, encoder, matcher, new SessionOptions { MinInterCommandDelayMs = 100 })` |
| `ConcurrentDictionary<Cmd, AutoResetEvent/Queue>` request matching | `session.Request(...)` / `await session.RequestAsync(...)` (or `FramePredicate` for ad-hoc matching) |
| Multi-line AT loop collecting until `"OK"` / `"ERROR"` | `session.RequestUntil(...)` / `await session.RequestUntilAsync(...)` |
| Pure push / streaming device (GPS, scanner, scale) | Subscribe to `session.FrameReceived += (in FrameView f) => ...` (no request matching required) |
| Custom trigger + status polling loop with retry & fault check | `session.Trigger(...).PollStatus(...).ConfirmWhen(...).AbortWhen(...).Execute[Async](...)` |
| Hardcoded `new SerialPort("COM3")` untestable without hardware | Inject `IByteTransport`: `SerialPortTransport` in production, `LoopbackTransport` in tests, `RecordingByteTransport` for `.jsonl` capture & offline replay |
