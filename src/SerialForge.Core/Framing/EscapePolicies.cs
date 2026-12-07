using System.Collections.Generic;
using SerialForge.Core.Buffers;

namespace SerialForge.Core.Framing
{
    /// <summary>Human-readable summary of an <see cref="IEscapePolicy"/> configuration.</summary>
    public readonly struct EscapePolicyInfo
    {
        /// <summary>Initializes an <see cref="EscapePolicyInfo"/> descriptor.</summary>
        public EscapePolicyInfo(string name, byte startByte, byte endByte, byte? escapePrefix, string ruleExpression)
        {
            Name = name;
            StartByte = startByte;
            EndByte = endByte;
            EscapePrefix = escapePrefix;
            RuleExpression = ruleExpression;
        }

        /// <summary>Gets the policy name.</summary>
        public string Name { get; }

        /// <summary>Gets the frame start delimiter byte.</summary>
        public byte StartByte { get; }

        /// <summary>Gets the frame end delimiter byte.</summary>
        public byte EndByte { get; }

        /// <summary>Gets the escape prefix byte, or <c>null</c> if unused.</summary>
        public byte? EscapePrefix { get; }

        /// <summary>Gets the symbolic escape transformation expression.</summary>
        public string RuleExpression { get; }
    }

    /// <summary>
    /// Value-type escape policy specialized by <see cref="DelimitedEscapeFrameDecoder{TEscapePolicy}"/>
    /// and <see cref="DelimitedEscapeFrameEncoder{TEscapePolicy}"/> so the JIT inlines per-byte stuffing logic.
    /// </summary>
    public interface IEscapePolicy
    {
        /// <summary>Gets the start-of-frame delimiter byte.</summary>
        byte StartByte { get; }

        /// <summary>Gets the end-of-frame delimiter byte.</summary>
        byte EndByte { get; }

        /// <summary>Returns <c>true</c> if <paramref name="wireByte"/> introduces a two-byte escape sequence.</summary>
        bool IsEscapePrefix(byte wireByte);

        /// <summary>Encodes <paramref name="rawByte"/> into an escape prefix and token if escaping is required.</summary>
        bool TryEncode(byte rawByte, out byte escapePrefix, out byte escapedToken);

        /// <summary>Restores the original unescaped byte from <paramref name="escapedToken"/>.</summary>
        bool TryDecode(byte escapedToken, out byte restoredByte);

        /// <summary>Returns diagnostic metadata describing this policy.</summary>
        EscapePolicyInfo Describe();
    }

    /// <summary>Escape policy where delimiters share a high nibble and tokens replace that high nibble (e.g. <c>0xF0..0xFA</c> with <c>0xF5 0x50/55/5A</c>).</summary>
    public readonly struct NibbleMaskEscapePolicy : IEscapePolicy
    {
        private readonly byte _escapePrefix;
        private readonly byte _tokenHighNibble;

        /// <summary>Initializes the default <c>0xF0..0xFA</c> / <c>0xF5 0x5x</c> nibble-mask policy.</summary>
        public NibbleMaskEscapePolicy()
            : this(0xF0, 0xFA, 0xF5, 0x50)
        {
        }

        /// <summary>Initializes a nibble-mask escape policy where start, end, and escape prefix share the same high nibble.</summary>
        public NibbleMaskEscapePolicy(
            byte startByte,
            byte endByte = 0xFA,
            byte escapePrefix = 0xF5,
            byte tokenHighNibble = 0x50)
        {
            if ((startByte & 0xF0) != (endByte & 0xF0) || (startByte & 0xF0) != (escapePrefix & 0xF0))
            {
                throw new System.ArgumentException(
                    "NibbleMaskEscapePolicy requires startByte, endByte, and escapePrefix to share the same high nibble.",
                    nameof(startByte));
            }

            StartByte = startByte;
            EndByte = endByte;
            _escapePrefix = escapePrefix;
            _tokenHighNibble = (byte)(tokenHighNibble & 0xF0);
        }

        /// <inheritdoc />
        public byte StartByte { get; }
        /// <inheritdoc />
        public byte EndByte { get; }

        /// <inheritdoc />
        public bool IsEscapePrefix(byte wireByte) => wireByte == _escapePrefix;

        /// <inheritdoc />
        public bool TryEncode(byte rawByte, out byte escapePrefix, out byte escapedToken)
        {
            if (rawByte == StartByte || rawByte == EndByte || rawByte == _escapePrefix)
            {
                escapePrefix = _escapePrefix;
                escapedToken = (byte)(_tokenHighNibble | (rawByte & 0x0F));
                return true;
            }
            escapePrefix = 0;
            escapedToken = 0;
            return false;
        }

        /// <inheritdoc />
        public bool TryDecode(byte escapedToken, out byte restoredByte)
        {
            byte candidate = (byte)((StartByte & 0xF0) | (escapedToken & 0x0F));
            if ((escapedToken & 0xF0) == _tokenHighNibble &&
                (candidate == StartByte || candidate == EndByte || candidate == _escapePrefix))
            {
                restoredByte = candidate;
                return true;
            }
            restoredByte = 0;
            return false;
        }

        /// <inheritdoc />
        public EscapePolicyInfo Describe() => new EscapePolicyInfo(
            nameof(NibbleMaskEscapePolicy),
            StartByte,
            EndByte,
            _escapePrefix,
            $"token = 0x{_tokenHighNibble:X2} | (raw & 0x0F)");
    }

    /// <summary>HDLC / RFC 1662 async byte-stuffing policy (default flag <c>0x7E</c>, escape <c>0x7D</c>, XOR <c>0x20</c>).</summary>
    public readonly struct HdlcXorEscapePolicy : IEscapePolicy
    {
        private readonly byte _escapeByte;
        private readonly byte _xorMask;
        private readonly bool _escapeControlChars;

        /// <summary>Initializes the standard HDLC <c>0x7E</c> / <c>0x7D ^ 0x20</c> escape policy.</summary>
        public HdlcXorEscapePolicy()
            : this(0x7E, 0x7D, 0x20, false)
        {
        }

        /// <summary>Initializes a custom HDLC-style XOR escape policy.</summary>
        public HdlcXorEscapePolicy(
            byte flagByte,
            byte escapeByte = 0x7D,
            byte xorMask = 0x20,
            bool escapeControlChars = false)
        {
            StartByte = flagByte;
            EndByte = flagByte;
            _escapeByte = escapeByte;
            _xorMask = xorMask;
            _escapeControlChars = escapeControlChars;
        }

        /// <inheritdoc />
        public byte StartByte { get; }
        /// <inheritdoc />
        public byte EndByte { get; }

        /// <inheritdoc />
        public bool IsEscapePrefix(byte wireByte) => wireByte == _escapeByte;

        /// <inheritdoc />
        public bool TryEncode(byte rawByte, out byte escapePrefix, out byte escapedToken)
        {
            if (rawByte == StartByte || rawByte == _escapeByte || (_escapeControlChars && rawByte < 0x20))
            {
                escapePrefix = _escapeByte;
                escapedToken = (byte)(rawByte ^ _xorMask);
                return true;
            }
            escapePrefix = 0;
            escapedToken = 0;
            return false;
        }

        /// <inheritdoc />
        public bool TryDecode(byte escapedToken, out byte restoredByte)
        {
            // A raw flag delimiter after an escape prefix (e.g. RFC 1662 7D 7E) is an abort/delimiter, not an escaped byte.
            if (escapedToken == StartByte || escapedToken == EndByte)
            {
                restoredByte = 0;
                return false;
            }
            restoredByte = (byte)(escapedToken ^ _xorMask);
            return true;
        }

        /// <inheritdoc />
        public EscapePolicyInfo Describe() => new EscapePolicyInfo(
            nameof(HdlcXorEscapePolicy),
            StartByte,
            EndByte,
            _escapeByte,
            $"token = raw ^ 0x{_xorMask:X2}");
    }

    /// <summary>RFC 1055 SLIP byte-stuffing policy (<c>0xC0</c> END, <c>0xDB</c> ESC).</summary>
    public readonly struct SlipEscapePolicy : IEscapePolicy
    {
        /// <inheritdoc />
        public byte StartByte => 0xC0;
        /// <inheritdoc />
        public byte EndByte => 0xC0;
        /// <inheritdoc />
        public bool IsEscapePrefix(byte wireByte) => wireByte == 0xDB;

        /// <inheritdoc />
        public bool TryEncode(byte rawByte, out byte escapePrefix, out byte escapedToken)
        {
            if (rawByte == 0xC0) { escapePrefix = 0xDB; escapedToken = 0xDC; return true; }
            if (rawByte == 0xDB) { escapePrefix = 0xDB; escapedToken = 0xDD; return true; }
            escapePrefix = 0;
            escapedToken = 0;
            return false;
        }

        /// <inheritdoc />
        public bool TryDecode(byte escapedToken, out byte restoredByte)
        {
            if (escapedToken == 0xDC) { restoredByte = 0xC0; return true; }
            if (escapedToken == 0xDD) { restoredByte = 0xDB; return true; }
            restoredByte = 0;
            return false;
        }

        /// <inheritdoc />
        public EscapePolicyInfo Describe() => new EscapePolicyInfo(
            nameof(SlipEscapePolicy), 0xC0, 0xC0, 0xDB, "0xC0->DB DC, 0xDB->DB DD");
    }

    /// <summary>
    /// 256-entry direct lookup table escape policy for runtime-configured protocols.
    /// </summary>
    public readonly struct LookupTableEscapePolicy : IEscapePolicy
    {
        private readonly byte? _escapeByte;
        private readonly byte[] _decodeTable;
        private readonly bool[] _decodeValid;
        private readonly byte[] _encodeTable;
        private readonly bool[] _encodeValid;

        /// <summary>Initializes a lookup-table escape policy from byte token-to-restored mappings.</summary>
        public LookupTableEscapePolicy(
            byte startByte,
            byte endByte,
            byte? escapeByte,
            IDictionary<byte, byte>? tokenToRestoredMap)
        {
            StartByte = startByte;
            EndByte = endByte;
            _escapeByte = escapeByte;
            _decodeTable = new byte[256];
            _decodeValid = new bool[256];
            _encodeTable = new byte[256];
            _encodeValid = new bool[256];

            if (tokenToRestoredMap != null)
            {
                foreach (var kv in tokenToRestoredMap)
                {
                    _decodeTable[kv.Key] = kv.Value;
                    _decodeValid[kv.Key] = true;
                    _encodeTable[kv.Value] = kv.Key;
                    _encodeValid[kv.Value] = true;
                }
            }
        }

        /// <summary>Initializes a lookup-table escape policy from hexadecimal token-to-restored mappings.</summary>
        public LookupTableEscapePolicy(
            byte startByte,
            byte endByte,
            byte? escapeByte,
            IDictionary<string, string>? hexTokenToRestoredMap)
        {
            StartByte = startByte;
            EndByte = endByte;
            _escapeByte = escapeByte;
            _decodeTable = new byte[256];
            _decodeValid = new bool[256];
            _encodeTable = new byte[256];
            _encodeValid = new bool[256];

            if (hexTokenToRestoredMap != null)
            {
                foreach (var kv in hexTokenToRestoredMap)
                {
                    byte token = HexCodec.ParseByte(kv.Key);
                    byte restored = HexCodec.ParseByte(kv.Value);
                    _decodeTable[token] = restored;
                    _decodeValid[token] = true;
                    _encodeTable[restored] = token;
                    _encodeValid[restored] = true;
                }
            }
        }

        /// <inheritdoc />
        public byte StartByte { get; }
        /// <inheritdoc />
        public byte EndByte { get; }

        /// <inheritdoc />
        public bool IsEscapePrefix(byte wireByte) => _escapeByte.HasValue && wireByte == _escapeByte.Value;

        /// <inheritdoc />
        public bool TryEncode(byte rawByte, out byte escapePrefix, out byte escapedToken)
        {
            if (_escapeByte.HasValue && _encodeValid != null && _encodeValid[rawByte])
            {
                escapePrefix = _escapeByte.Value;
                escapedToken = _encodeTable[rawByte];
                return true;
            }
            escapePrefix = 0;
            escapedToken = 0;
            return false;
        }

        /// <inheritdoc />
        public bool TryDecode(byte escapedToken, out byte restoredByte)
        {
            if (_decodeValid != null && _decodeValid[escapedToken])
            {
                restoredByte = _decodeTable[escapedToken];
                return true;
            }
            restoredByte = 0;
            return false;
        }

        /// <inheritdoc />
        public EscapePolicyInfo Describe() => new EscapePolicyInfo(
            nameof(LookupTableEscapePolicy), StartByte, EndByte, _escapeByte, "256-entry direct lookup");
    }
}
