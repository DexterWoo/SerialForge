# Changelog

All notable changes to SerialForge are documented in this file.

## [0.5.0] - 2026-12-07

### Added
- Layered multi-package architecture: `SerialForge.Core` (zero external dependencies on `net8.0`; `System.Memory` + `System.Threading.Tasks.Extensions` on `netstandard2.0`), `SerialForge.SerialPort`, `SerialForge.Tcp`, and `SerialForge.Diagnostics`.
- Universal streaming frame decoders and encoders:
  - `LengthPrefixedFrameDecoder` / `LengthPrefixedFrameEncoder` with optional multi-byte `SyncHeader`, `Trailer`, 1/2/4-byte LE/BE length fields, `LengthAdjustment`, and 1-byte sliding resynchronization on length/trailer/checksum anomalies.
  - `DelimitedEscapeFrameDecoder<TEscapePolicy>` / `DelimitedEscapeFrameEncoder<TEscapePolicy>` with compile-time struct policies (`NibbleMaskEscapePolicy`, `HdlcXorEscapePolicy`, `SlipEscapePolicy`, `LookupTableEscapePolicy`), single/double shared-flag back-to-back support, and `7D 7E` abort recovery.
  - `DelimiterFrameDecoder` / `DelimiterFrameEncoder` with multi-byte start/end delimiters and `IgnoreEmptyFrames` for AT/SCPI streams.
  - `FixedLengthFrameDecoder` / `FixedLengthFrameEncoder` with sync header alignment and checksum resynchronization.
  - `CobsFrameDecoder` / `CobsFrameEncoder` supporting arbitrary payload lengths including >254-byte runs.
  - `IdleGapFrameDecoder` with proactive background timer flushing inside `ProtocolSession`.
- Table-driven checksums (`Sum8`, `Xor8`, `TwosComplement8`, `Sum16`, `Crc8`, `Crc8Maxim`, `Crc16Modbus`, `Crc16CcittFalse`, `Crc16Xmodem`, `Crc16Kermit`, `Crc32`) via 256-entry lookup tables and `ChecksumSpec`.
- Two-level zero-double-return frame ownership (`FrameView` stack view and single-owner `FrameLease` backed by `ArrayPool<byte>.Shared`).
- `ProtocolSession` with keyed request correlation (`FrameMatchers`), ordered TX-gate waiter registration, end-to-end request timeout SLAs, `HalfDuplex` bus serialization, bounded drop-oldest unsolicited queues, callback exception isolation (`CallbackException`), and `PolledTransactionBuilder` with dynamic per-poll factories.
- `SerialPortTransport` over `BaseStream.ReadAsync` (avoiding `SerialPort.DataReceived`, safe `DtrEnable = false` default, configurable `FlushOnWrite`), `TcpByteTransport`, `StreamByteTransport`, and `LoopbackTransport`.
- AOT-safe `CaptureLogWriter`, `CaptureLogReader`, `RecordingByteTransport`, and `serialforge` CLI (`ports`, `checksum`, `decode`, `replay`).
