using System;
using System.IO;
using System.Text;
using System.Text.Json;
using SerialForge.Core.Buffers;

namespace SerialForge.Diagnostics
{
    /// <summary>
    /// Thread-safe, NativeAOT-compatible JSONL wire capture writer.
    /// </summary>
    public sealed class CaptureLogWriter : IDisposable
    {
        private readonly object _gate = new object();
        private readonly TextWriter _writer;
        private readonly bool _ownsWriter;
        private readonly MemoryStream _lineBuffer = new MemoryStream(256);
        private bool _disposed;

        /// <summary>Opens or creates a UTF-8 JSONL capture file at <paramref name="filePath"/>.</summary>
        public CaptureLogWriter(string filePath, bool append = false)
            : this(new StreamWriter(filePath, append, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)), ownsWriter: true)
        {
        }

        /// <summary>Initializes a capture writer targeting <paramref name="writer"/>.</summary>
        public CaptureLogWriter(TextWriter writer, bool ownsWriter = false)
        {
            _writer = writer ?? throw new ArgumentNullException(nameof(writer));
            _ownsWriter = ownsWriter;
        }

        /// <summary>Writes a timestamped wire chunk to the capture stream.</summary>
        public void Write(long timestampMs, CaptureDirection direction, ReadOnlySpan<byte> rawBytes)
        {
            string hex = HexCodec.ToHex(rawBytes);

            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(CaptureLogWriter));

                _lineBuffer.SetLength(0);
                using (var json = new Utf8JsonWriter(_lineBuffer))
                {
                    json.WriteStartObject();
                    json.WriteNumber("tMs", timestampMs);
                    json.WriteString("dir", direction == CaptureDirection.Tx ? "TX" : "RX");
                    json.WriteString("hex", hex);
                    json.WriteEndObject();
                }

                string line = Encoding.UTF8.GetString(_lineBuffer.GetBuffer(), 0, (int)_lineBuffer.Length);
                _writer.WriteLine(line);
            }
        }

        /// <summary>Flushes buffered capture lines to the underlying writer.</summary>
        public void Flush()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _writer.Flush();
            }
        }

        /// <summary>Flushes remaining data and disposes the writer if owned.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _writer.Flush();
                if (_ownsWriter)
                {
                    _writer.Dispose();
                }
                _lineBuffer.Dispose();
            }
        }
    }
}
