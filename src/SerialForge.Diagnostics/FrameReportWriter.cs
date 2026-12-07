using System;
using System.IO;
using System.Text;
using System.Text.Json;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;

namespace SerialForge.Diagnostics
{
    /// <summary>AOT-safe JSON diagnostic formatter for decoded and anomalous <see cref="FrameView"/> instances.</summary>
    public static class FrameReportWriter
    {
        /// <summary>Formats <paramref name="frame"/> as a JSON string.</summary>
        public static string FormatJson(in FrameView frame, bool indented = false)
        {
            using var ms = new MemoryStream(256);
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
            {
                WriteJson(writer, in frame);
            }
            return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }

        /// <summary>Writes <paramref name="frame"/> as a JSON object into <paramref name="writer"/>.</summary>
        public static void WriteJson(Utf8JsonWriter writer, in FrameView frame)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));

            writer.WriteStartObject();
            writer.WriteBoolean("isValid", frame.IsValid);
            writer.WriteString("anomaly", frame.Anomaly.ToString());
            if (frame.AnomalyDetail != 0)
            {
                writer.WriteString("anomalyDetailHex", frame.AnomalyDetail.ToString("X2"));
            }
            writer.WriteNumber("escapeCount", frame.EscapeCount);
            writer.WriteNumber("frameLength", frame.Frame.Length);
            writer.WriteString("frameHex", HexCodec.ToHex(frame.Frame));
            if (frame.HasDistinctRawWire)
            {
                writer.WriteString("rawWireHex", HexCodec.ToHex(frame.RawWire));
            }
            writer.WriteEndObject();
        }
    }
}
