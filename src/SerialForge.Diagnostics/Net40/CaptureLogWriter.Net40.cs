using System;
using System.Globalization;
using System.IO;
using System.Text;
using SerialForge.Core.Buffers;

namespace SerialForge.Diagnostics
{
    /// <summary>
    /// Thread-safe, zero-dependency JSONL wire capture writer for <c>net40</c>.
    /// </summary>
    public sealed class CaptureLogWriter : IDisposable
    {
        private readonly object _gate = new object();
        private readonly TextWriter _writer;
        private readonly bool _ownsWriter;
        private readonly StringBuilder _lineBuilder = new StringBuilder(256);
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
        public void Write(long timestampMs, CaptureDirection direction, ReadOnlyByteSlice rawBytes)
        {
            string hex = HexCodec.ToHex(rawBytes);

            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(CaptureLogWriter));

                _lineBuilder.Length = 0;
                _lineBuilder.Append("{\"tMs\":");
                _lineBuilder.Append(timestampMs.ToString(CultureInfo.InvariantCulture));
                _lineBuilder.Append(",\"dir\":\"");
                _lineBuilder.Append(direction == CaptureDirection.Tx ? "TX" : "RX");
                _lineBuilder.Append("\",\"hex\":\"");
                _lineBuilder.Append(hex);
                _lineBuilder.Append("\"}");

                _writer.WriteLine(_lineBuilder.ToString());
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
            }
        }
    }
}
