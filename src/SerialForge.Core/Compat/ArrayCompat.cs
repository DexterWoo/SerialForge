using System;

namespace SerialForge.Core.Compat
{
    internal static class ArrayCompat
    {
#if NET40
        public static readonly byte[] EmptyBytes = new byte[0];
#else
        public static byte[] EmptyBytes => Array.Empty<byte>();
#endif
    }
}
