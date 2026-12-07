using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;

namespace SerialForge.Diagnostics
{
    /// <summary>
    /// Zero-dependency JSONL capture log reader and deterministic replay helper for <c>net40</c>.
    /// </summary>
    public static class CaptureLogReader
    {
        /// <summary>Reads all capture records from a <c>.jsonl</c> file.</summary>
        public static IList<CaptureRecord> ReadFile(string filePath)
        {
            using var reader = File.OpenText(filePath);
            return ReadAll(reader);
        }

        /// <summary>Reads all capture records from <paramref name="reader"/>.</summary>
        public static IList<CaptureRecord> ReadAll(TextReader reader)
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

        /// <summary>Parses a single flat JSONL capture object into a <see cref="CaptureRecord"/>.</summary>
        public static CaptureRecord ParseLine(string jsonLine)
        {
            if (string.IsNullOrWhiteSpace(jsonLine))
                throw new FormatException("JSONL capture line cannot be empty.");

            long tMs = 0;
            string dirStr = "RX";
            string? hex = null;

            int i = 0;
            int n = jsonLine.Length;
            SkipWhitespace(jsonLine, ref i);
            if (i >= n || jsonLine[i] != '{')
                throw new FormatException($"Expected JSON object in capture line: '{jsonLine}'.");
            i++;

            while (i < n)
            {
                SkipWhitespace(jsonLine, ref i);
                if (i < n && jsonLine[i] == '}') break;

                string key = ReadJsonString(jsonLine, ref i);
                SkipWhitespace(jsonLine, ref i);
                if (i >= n || jsonLine[i] != ':')
                    throw new FormatException($"Expected ':' after key '{key}' in capture line.");
                i++;
                SkipWhitespace(jsonLine, ref i);

                if (i < n && jsonLine[i] == '"')
                {
                    string val = ReadJsonString(jsonLine, ref i);
                    if (string.Equals(key, "dir", StringComparison.Ordinal) ||
                        string.Equals(key, "direction", StringComparison.Ordinal))
                    {
                        dirStr = val;
                    }
                    else if (string.Equals(key, "hex", StringComparison.Ordinal) ||
                             string.Equals(key, "rawHex", StringComparison.Ordinal))
                    {
                        hex = val;
                    }
                }
                else
                {
                    string token = ReadJsonToken(jsonLine, ref i);
                    if (string.Equals(key, "tMs", StringComparison.Ordinal))
                    {
                        tMs = long.Parse(token, CultureInfo.InvariantCulture);
                    }
                }

                SkipWhitespace(jsonLine, ref i);
                if (i < n && jsonLine[i] == ',')
                {
                    i++;
                }
            }

            CaptureDirection dir = string.Equals(dirStr, "TX", StringComparison.OrdinalIgnoreCase)
                ? CaptureDirection.Tx
                : CaptureDirection.Rx;

            return new CaptureRecord(tMs, dir, HexCodec.FromHex(hex));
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

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static string ReadJsonString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"')
                throw new FormatException("Expected JSON string literal.");
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        default: sb.Append(esc); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            throw new FormatException("Unterminated JSON string literal.");
        }

        private static string ReadJsonToken(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && s[i] != ',' && s[i] != '}' && !char.IsWhiteSpace(s[i]))
            {
                i++;
            }
            return s.Substring(start, i - start);
        }
    }
}
