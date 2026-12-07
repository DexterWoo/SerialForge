using System;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Buffers
{
    /// <summary>Provides allocation-lean hexadecimal parsing and formatting helpers.</summary>
    public static class HexCodec
    {
        private const string Alphabet = "0123456789ABCDEF";

        /// <summary>Parses a single hex byte (e.g. <c>AA</c> or <c>0xAA</c>).</summary>
        public static byte ParseByte(string hex)
        {
            byte[] raw = FromHex(hex);
            if (raw.Length != 1)
                throw new FormatException($"Expected 1 hex byte, got '{hex}'.");
            return raw[0];
        }

        /// <summary>Parses a hex string (optionally containing spaces, hyphens, colons, or <c>0x</c> prefixes) into bytes.</summary>
        public static byte[] FromHex(string? hex)
        {
            if (!TryFromHexCore(hex, out byte[] bytes, out string? error))
                throw new FormatException(error);
            return bytes;
        }

        /// <summary>Attempts to parse a hex string into bytes without throwing on invalid input.</summary>
        public static bool TryFromHex(string? hex, out byte[] bytes) =>
            TryFromHexCore(hex, out bytes, out _);

        /// <summary>Formats a byte span as uppercase hex separated by <paramref name="separator"/>.</summary>
        public static string ToHex(ReadOnlyByteSpan bytes, string separator = "-")
        {
            if (bytes.IsEmpty) return string.Empty;
            separator ??= string.Empty;

            int charLen = (bytes.Length * 2) + ((bytes.Length - 1) * separator.Length);
            char[] rented = ArrayPool<char>.Shared.Rent(charLen);
            try
            {
                int pos = 0;
                for (int i = 0; i < bytes.Length; i++)
                {
                    if (i > 0 && separator.Length > 0)
                    {
                        separator.CopyTo(0, rented, pos, separator.Length);
                        pos += separator.Length;
                    }

                    byte b = bytes[i];
                    rented[pos++] = Alphabet[b >> 4];
                    rented[pos++] = Alphabet[b & 0x0F];
                }

                return new string(rented, 0, charLen);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }

        private static bool TryFromHexCore(string? hex, out byte[] bytes, out string? error)
        {
            if (string.IsNullOrWhiteSpace(hex))
            {
                bytes = ArrayCompat.EmptyBytes;
                error = null;
                return true;
            }

            string text = hex!;
            int nibbleCount = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '0' && i + 1 < text.Length && (text[i + 1] == 'x' || text[i + 1] == 'X'))
                {
                    i++;
                    continue;
                }

                if (HexVal(c) >= 0)
                {
                    nibbleCount++;
                }
                else if (c != '-' && c != ':' && !char.IsWhiteSpace(c))
                {
                    bytes = ArrayCompat.EmptyBytes;
                    error = $"Invalid hex character '{c}' in '{hex}'.";
                    return false;
                }
            }

            if ((nibbleCount & 1) != 0)
            {
                bytes = ArrayCompat.EmptyBytes;
                error = $"Hex input '{hex}' has an odd nibble count ({nibbleCount}).";
                return false;
            }

            if (nibbleCount == 0)
            {
                bytes = ArrayCompat.EmptyBytes;
                error = null;
                return true;
            }

            byte[] result = new byte[nibbleCount >> 1];
            int outIdx = 0;
            int highNibble = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '0' && i + 1 < text.Length && (text[i + 1] == 'x' || text[i + 1] == 'X'))
                {
                    i++;
                    continue;
                }

                int v = HexVal(c);
                if (v < 0) continue;

                if (highNibble < 0)
                {
                    highNibble = v;
                }
                else
                {
                    result[outIdx++] = (byte)((highNibble << 4) | v);
                    highNibble = -1;
                }
            }

            bytes = result;
            error = null;
            return true;
        }

        private static int HexVal(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }
    }
}
