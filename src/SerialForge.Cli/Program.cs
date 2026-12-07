using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using SerialForge.Core.Buffers;
using SerialForge.Core.Checksums;
using SerialForge.Core.Framing;
using SerialForge.Diagnostics;
using SerialForge.SerialPort;

namespace SerialForge.Cli
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h")
            {
                PrintHelp();
                return 0;
            }

            try
            {
                string sub = args[0].ToLowerInvariant();
                var opts = ParseOpts(args);

                switch (sub)
                {
                    case "ports":
                    {
                        using var ms = new MemoryStream(128);
                        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                        {
                            writer.WriteStartObject();
                            writer.WriteStartArray("ports");
                            foreach (string port in SerialPortTransport.GetPortNames())
                            {
                                writer.WriteStringValue(port);
                            }
                            writer.WriteEndArray();
                            writer.WriteEndObject();
                        }
                        Console.WriteLine(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
                        return 0;
                    }

                    case "checksum":
                    {
                        ChecksumAlgorithm algo = ParseAlgorithm(RequireOpt(opts, "--algo"));
                        byte[] data = HexCodec.FromHex(RequireOpt(opts, "--hex"));
                        Endianness endian = opts.TryGetValue("--endian", out var e) && string.Equals(e, "big", StringComparison.OrdinalIgnoreCase)
                            ? Endianness.Big
                            : Endianness.Little;

                        int width = ChecksumAlgorithms.GetByteWidth(algo);
                        uint value = ChecksumAlgorithms.ComputeUInt32(algo, data);
                        byte[] wire = new byte[width];
                        ChecksumAlgorithms.Write(algo, data, wire, endian);

                        using var ms = new MemoryStream(128);
                        using (var writer = new Utf8JsonWriter(ms))
                        {
                            writer.WriteStartObject();
                            writer.WriteString("algorithm", algo.ToString());
                            writer.WriteString("endianness", endian.ToString());
                            writer.WriteString("hex", value.ToString($"X{Math.Max(2, width * 2)}"));
                            writer.WriteNumber("uint32", value);
                            writer.WriteString("wireHex", HexCodec.ToHex(wire));
                            writer.WriteEndObject();
                        }
                        Console.WriteLine(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
                        return 0;
                    }

                    case "decode":
                    {
                        using IFrameDecoder decoder = BuildDecoder(opts);
                        byte[] wire = HexCodec.FromHex(RequireOpt(opts, "--hex"));

                        using var ms = new MemoryStream(512);
                        int count = 0;
                        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                        {
                            writer.WriteStartObject();
                            writer.WriteStartArray("frames");
                            decoder.Feed(wire, nowMs: 0, (in FrameView frame) =>
                            {
                                count++;
                                FrameReportWriter.WriteJson(writer, in frame);
                            });
                            if (decoder.HasPartialFrame && decoder.SilenceTimeoutMs > 0)
                            {
                                decoder.TryFlushTimeout(long.MaxValue / 2, (in FrameView frame) =>
                                {
                                    count++;
                                    FrameReportWriter.WriteJson(writer, in frame);
                                });
                            }
                            writer.WriteEndArray();
                            writer.WriteNumber("frameCount", count);
                            writer.WriteEndObject();
                        }
                        Console.WriteLine(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
                        return 0;
                    }

                    case "replay":
                    {
                        using IFrameDecoder decoder = BuildDecoder(opts);
                        var records = CaptureLogReader.ReadFile(RequireOpt(opts, "--capture"));

                        using var ms = new MemoryStream(1024);
                        int count = 0;
                        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                        {
                            writer.WriteStartObject();
                            writer.WriteStartArray("frames");
                            CaptureLogReader.Replay(records, decoder, (in FrameView frame) =>
                            {
                                count++;
                                FrameReportWriter.WriteJson(writer, in frame);
                            });
                            writer.WriteEndArray();
                            writer.WriteNumber("frameCount", count);
                            writer.WriteEndObject();
                        }
                        Console.WriteLine(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
                        return 0;
                    }

                    default:
                        Console.Error.WriteLine($"Unknown subcommand '{sub}'.");
                        PrintHelp();
                        return 1;
                }
            }
            catch (Exception ex)
            {
                using var ms = new MemoryStream(128);
                using (var writer = new Utf8JsonWriter(ms))
                {
                    writer.WriteStartObject();
                    writer.WriteString("error", ex.GetType().Name);
                    writer.WriteString("message", ex.Message);
                    writer.WriteEndObject();
                }
                Console.Error.WriteLine(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
                return 2;
            }
        }

        private static IFrameDecoder BuildDecoder(Dictionary<string, string> opts)
        {
            string mode = RequireOpt(opts, "--mode").ToLowerInvariant();
            int maxBytes = opts.TryGetValue("--max-bytes", out var mb) ? int.Parse(mb) : 1024;
            int timeoutMs = opts.TryGetValue("--timeout-ms", out var tm) ? int.Parse(tm) : 250;
            int minLen = opts.TryGetValue("--min-len", out var ml) ? int.Parse(ml) : 0;
            bool includeDelim = opts.TryGetValue("--include-delimiters", out var id) && bool.Parse(id);
            ChecksumSpec? checksum = opts.TryGetValue("--checksum", out var cs) ? ParseChecksumSpec(cs) : null;

            switch (mode)
            {
                case "nibble":
                case "delimited-nibble":
                {
                    byte start = opts.TryGetValue("--start", out var s) ? HexCodec.ParseByte(s) : (byte)0xF0;
                    byte end = opts.TryGetValue("--end", out var e) ? HexCodec.ParseByte(e) : (byte)0xFA;
                    byte esc = opts.TryGetValue("--esc", out var x) ? HexCodec.ParseByte(x) : (byte)0xF5;
                    bool inc = opts.ContainsKey("--include-delimiters") ? includeDelim : true;
                    return new DelimitedEscapeFrameDecoder<NibbleMaskEscapePolicy>(
                        new NibbleMaskEscapePolicy(start, end, esc),
                        new DelimitedEscapeOptions
                        {
                            MaxFrameBytes = maxBytes,
                            InterByteTimeoutMs = timeoutMs,
                            MinFrameLength = minLen,
                            IncludeDelimiters = inc,
                            Checksum = checksum
                        });
                }

                case "hdlc":
                {
                    byte flag = opts.TryGetValue("--start", out var s) ? HexCodec.ParseByte(s) : (byte)0x7E;
                    byte esc = opts.TryGetValue("--esc", out var x) ? HexCodec.ParseByte(x) : (byte)0x7D;
                    return new DelimitedEscapeFrameDecoder<HdlcXorEscapePolicy>(
                        new HdlcXorEscapePolicy(flag, esc),
                        new DelimitedEscapeOptions
                        {
                            MaxFrameBytes = maxBytes,
                            InterByteTimeoutMs = timeoutMs,
                            MinFrameLength = minLen,
                            IncludeDelimiters = includeDelim,
                            Checksum = checksum
                        });
                }

                case "slip":
                    return new DelimitedEscapeFrameDecoder<SlipEscapePolicy>(
                        new SlipEscapePolicy(),
                        new DelimitedEscapeOptions
                        {
                            MaxFrameBytes = maxBytes,
                            InterByteTimeoutMs = timeoutMs,
                            MinFrameLength = minLen,
                            IncludeDelimiters = includeDelim,
                            Checksum = checksum
                        });

                case "delimiter":
                    return new DelimiterFrameDecoder(new DelimiterFrameOptions
                    {
                        StartDelimiter = opts.TryGetValue("--start", out var st) ? HexCodec.FromHex(st) : Array.Empty<byte>(),
                        EndDelimiter = opts.TryGetValue("--end", out var en) ? HexCodec.FromHex(en) : new byte[] { (byte)'\r', (byte)'\n' },
                        IncludeDelimiters = includeDelim,
                        MaxFrameBytes = maxBytes,
                        InterByteTimeoutMs = timeoutMs,
                        MinFrameLength = minLen,
                        Checksum = checksum
                    });

                case "length-prefixed":
                    return new LengthPrefixedFrameDecoder(new LengthPrefixedOptions
                    {
                        SyncHeader = opts.TryGetValue("--header", out var hdr) ? HexCodec.FromHex(hdr) : Array.Empty<byte>(),
                        LengthFieldOffset = opts.TryGetValue("--len-offset", out var lo) ? int.Parse(lo) : 0,
                        LengthFieldSize = opts.TryGetValue("--len-size", out var ls) ? int.Parse(ls) : 1,
                        LengthEndianness = opts.TryGetValue("--len-endian", out var le) && string.Equals(le, "big", StringComparison.OrdinalIgnoreCase)
                            ? Endianness.Big : Endianness.Little,
                        LengthAdjustment = opts.TryGetValue("--len-adj", out var la) ? int.Parse(la) : 0,
                        MinFrameLength = minLen,
                        MaxFrameLength = maxBytes,
                        InterByteTimeoutMs = timeoutMs,
                        Checksum = checksum
                    });

                case "fixed":
                    return new FixedLengthFrameDecoder(new FixedLengthOptions
                    {
                        FrameLength = int.Parse(RequireOpt(opts, "--frame-len")),
                        SyncHeader = opts.TryGetValue("--header", out var fh) ? HexCodec.FromHex(fh) : Array.Empty<byte>(),
                        InterByteTimeoutMs = timeoutMs,
                        Checksum = checksum
                    });

                case "cobs":
                    return new CobsFrameDecoder(new CobsOptions
                    {
                        Delimiter = opts.TryGetValue("--delim", out var d) ? HexCodec.ParseByte(d) : (byte)0x00,
                        MaxFrameBytes = maxBytes,
                        InterByteTimeoutMs = timeoutMs,
                        MinFrameLength = minLen,
                        Checksum = checksum
                    });

                case "idle-gap":
                    return new IdleGapFrameDecoder(new IdleGapOptions
                    {
                        IdleGapMs = opts.TryGetValue("--idle-ms", out var im) ? int.Parse(im) : 20,
                        MaxFrameBytes = maxBytes,
                        MinFrameLength = Math.Max(1, minLen),
                        Checksum = checksum
                    });

                default:
                    throw new ArgumentException($"Unsupported mode '{mode}'.");
            }
        }

        private static ChecksumSpec ParseChecksumSpec(string raw)
        {
            string[] parts = raw.Split(':');
            ChecksumAlgorithm algo = ParseAlgorithm(parts[0]);
            int start = parts.Length > 1 ? int.Parse(parts[1]) : 0;
            int width = ChecksumAlgorithms.GetByteWidth(algo);
            int? len = parts.Length > 2 && parts[2].Length > 0 ? int.Parse(parts[2]) : (int?)null;
            int target = parts.Length > 3 ? int.Parse(parts[3]) : -width;
            Endianness endian = parts.Length > 4 && string.Equals(parts[4], "big", StringComparison.OrdinalIgnoreCase)
                ? Endianness.Big : Endianness.Little;
            return new ChecksumSpec(algo, start, len, target, endian);
        }

        private static ChecksumAlgorithm ParseAlgorithm(string name)
        {
            switch (name.Trim().ToLowerInvariant())
            {
                case "none": return ChecksumAlgorithm.None;
                case "sum8": return ChecksumAlgorithm.Sum8;
                case "xor8": return ChecksumAlgorithm.Xor8;
                case "twos8":
                case "twoscomplement8": return ChecksumAlgorithm.TwosComplement8;
                case "sum16": return ChecksumAlgorithm.Sum16;
                case "crc8": return ChecksumAlgorithm.Crc8;
                case "crc8-maxim":
                case "crc8maxim": return ChecksumAlgorithm.Crc8Maxim;
                case "crc16-modbus":
                case "crc16modbus": return ChecksumAlgorithm.Crc16Modbus;
                case "crc16-ccitt":
                case "crc16ccitt":
                case "crc16ccittfalse": return ChecksumAlgorithm.Crc16CcittFalse;
                case "crc16-xmodem":
                case "crc16xmodem": return ChecksumAlgorithm.Crc16Xmodem;
                case "crc16-kermit":
                case "crc16kermit": return ChecksumAlgorithm.Crc16Kermit;
                case "crc32": return ChecksumAlgorithm.Crc32;
                default: throw new ArgumentException($"Unknown checksum algorithm '{name}'.");
            }
        }

        private static string RequireOpt(Dictionary<string, string> opts, string key)
        {
            if (!opts.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"Missing required option '{key}'.");
            return value;
        }

        private static Dictionary<string, string> ParseOpts(string[] args)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i + 1 < args.Length; i += 2)
            {
                dict[args[i]] = args[i + 1];
            }
            return dict;
        }

        private static void PrintHelp()
        {
            Console.WriteLine("serialforge ports");
            Console.WriteLine("serialforge checksum --algo <algo> --hex <bytes> [--endian little|big]");
            Console.WriteLine("serialforge decode   --mode <nibble|hdlc|slip|delimiter|length-prefixed|fixed|cobs|idle-gap> --hex <wireHex> [options]");
            Console.WriteLine("serialforge replay   --mode <...> --capture <jsonlPath> [options]");
            Console.WriteLine();
            Console.WriteLine("Mode options: --header <hex> --len-offset <n> --len-size <1|2|4> --len-endian <little|big> --len-adj <n>");
            Console.WriteLine("              --start <hex> --end <hex> --esc <hex> --frame-len <n> --delim <hex> --idle-ms <ms>");
            Console.WriteLine("              --include-delimiters <true|false> --min-len <n> --max-bytes <n> --timeout-ms <ms>");
            Console.WriteLine("              --checksum <algo[:start[:len[:target[:endian]]]>");
        }
    }
}
