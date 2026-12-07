using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;

namespace SerialForge.Diagnostics
{
    /// <summary>
    /// Reads timestamped <c>.jsonl</c> capture logs and deterministically replays them through any <see cref="IFrameDecoder"/>.
    /// </summary>
    public static class CaptureLogReader
    {
        /// <summary>Reads all capture records from a <c>.jsonl</c> file.</summary>
        public static IReadOnlyList<CaptureRecord> ReadFile(string filePath)
        {
            using var reader = File.OpenText(filePath);
            return ReadAll(reader);
        }

        /// <summary>Reads all capture records from <paramref name="reader"/>.</summary>
        public static IReadOnlyList<CaptureRecord> ReadAll(TextReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            var list = new List<CaptureRecord>();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                list.Add(ParseLine(line));
            }
            return list;
        }

        /// <summary>Parses a single JSONL capture line into a <see cref="CaptureRecord"/>.</summary>
        public static CaptureRecord ParseLine(string jsonLine)
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;

            long tMs = root.TryGetProperty("tMs", out var tProp) ? tProp.GetInt64() : 0;

            string dirStr = "RX";
            if (root.TryGetProperty("dir", out var dirProp) || root.TryGetProperty("direction", out dirProp))
            {
                dirStr = dirProp.GetString() ?? "RX";
            }

            CaptureDirection dir = string.Equals(dirStr, "TX", StringComparison.OrdinalIgnoreCase)
                ? CaptureDirection.Tx
                : CaptureDirection.Rx;

            string? hex = null;
            if (root.TryGetProperty("hex", out var hexProp) || root.TryGetProperty("rawHex", out hexProp))
            {
                hex = hexProp.GetString();
            }

            byte[] bytes = HexCodec.FromHex(hex);
            return new CaptureRecord(tMs, dir, bytes);
        }

        /// <summary>Feeds captured records chronologically into <paramref name="decoder"/> and invokes <paramref name="onFrame"/>.</summary>
        public static void Replay(
            IEnumerable<CaptureRecord> records,
            IFrameDecoder decoder,
            FrameCallback onFrame,
            bool rxOnly = true,
            bool flushTrailing = true)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            if (decoder == null) throw new ArgumentNullException(nameof(decoder));
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            foreach (var record in records)
            {
                if (rxOnly && record.Direction != CaptureDirection.Rx)
                    continue;
                decoder.Feed(record.RawBytes, record.TimestampMs, onFrame);
            }

            if (flushTrailing && decoder.HasPartialFrame)
            {
                decoder.TryFlushTimeout(long.MaxValue / 2, onFrame);
            }
        }
    }
}
