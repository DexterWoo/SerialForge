using System.Globalization;
using System.Text;
using SerialForge.Core.Buffers;
using SerialForge.Core.Framing;

namespace SerialForge.Diagnostics
{
    /// <summary>Zero-dependency JSON diagnostic formatter for decoded and anomalous <see cref="FrameView"/> instances on <c>net40</c>.</summary>
    public static class FrameReportWriter
    {
        /// <summary>Formats <paramref name="frame"/> as a JSON string.</summary>
        public static string FormatJson(in FrameView frame, bool indented = false)
        {
            string nl = indented ? "\n" : string.Empty;
            string pad = indented ? "  " : string.Empty;
            string sep = indented ? ": " : ":";

            var sb = new StringBuilder(192);
            sb.Append('{').Append(nl);
            sb.Append(pad).Append("\"isValid\"").Append(sep).Append(frame.IsValid ? "true" : "false").Append(',').Append(nl);
            sb.Append(pad).Append("\"anomaly\"").Append(sep).Append('"').Append(frame.Anomaly.ToString()).Append("\",").Append(nl);
            if (frame.AnomalyDetail != 0)
            {
                sb.Append(pad).Append("\"anomalyDetailHex\"").Append(sep).Append('"').Append(frame.AnomalyDetail.ToString("X2", CultureInfo.InvariantCulture)).Append("\",").Append(nl);
            }
            sb.Append(pad).Append("\"escapeCount\"").Append(sep).Append(frame.EscapeCount.ToString(CultureInfo.InvariantCulture)).Append(',').Append(nl);
            sb.Append(pad).Append("\"frameLength\"").Append(sep).Append(frame.Frame.Length.ToString(CultureInfo.InvariantCulture)).Append(',').Append(nl);
            sb.Append(pad).Append("\"frameHex\"").Append(sep).Append('"').Append(HexCodec.ToHex(frame.Frame)).Append('"');
            if (frame.HasDistinctRawWire)
            {
                sb.Append(',').Append(nl);
                sb.Append(pad).Append("\"rawWireHex\"").Append(sep).Append('"').Append(HexCodec.ToHex(frame.RawWire)).Append('"');
            }
            sb.Append(nl).Append('}');
            return sb.ToString();
        }
    }
}
