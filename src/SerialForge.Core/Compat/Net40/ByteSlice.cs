using System;
using SerialForge.Core.Compat;

namespace SerialForge.Core.Buffers
{
    /// <summary>
    /// Writable contiguous slice over a managed <see cref="byte"/> array used on <c>net40</c>
    /// where <c>System.Span&lt;byte&gt;</c> is unavailable.
    /// </summary>
    public readonly struct ByteSlice
    {
        private readonly byte[]? _array;
        private readonly int _offset;
        private readonly int _length;

        /// <summary>Gets an empty <see cref="ByteSlice"/>.</summary>
        public static ByteSlice Empty => default;

        /// <summary>Initializes a <see cref="ByteSlice"/> covering the entire <paramref name="array"/>.</summary>
        public ByteSlice(byte[]? array)
        {
            if (array == null || array.Length == 0)
            {
                _array = null;
                _offset = 0;
                _length = 0;
            }
            else
            {
                _array = array;
                _offset = 0;
                _length = array.Length;
            }
        }

        /// <summary>Initializes a <see cref="ByteSlice"/> over a sub-range of <paramref name="array"/>.</summary>
        public ByteSlice(byte[]? array, int start, int length)
        {
            if (array == null)
            {
                if (start != 0 || length != 0) throw new ArgumentOutOfRangeException(nameof(start));
                _array = null;
                _offset = 0;
                _length = 0;
                return;
            }

            if ((uint)start > (uint)array.Length || (uint)length > (uint)(array.Length - start))
                throw new ArgumentOutOfRangeException(nameof(length));

            _array = length == 0 ? null : array;
            _offset = length == 0 ? 0 : start;
            _length = length;
        }

        /// <summary>Initializes a <see cref="ByteSlice"/> from an <see cref="ArraySegment{T}"/>.</summary>
        public ByteSlice(ArraySegment<byte> segment)
            : this(segment.Array, segment.Offset, segment.Count)
        {
        }

        /// <summary>Gets the number of bytes in the slice.</summary>
        public int Length => _length;

        /// <summary>Gets whether the slice has zero length.</summary>
        public bool IsEmpty => _length == 0;

        /// <summary>Gets or sets the byte at <paramref name="index"/>.</summary>
        public byte this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
                return _array![_offset + index];
            }
            set
            {
                if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
                _array![_offset + index] = value;
            }
        }

        internal byte[]? RawArray => _array;
        internal int RawOffset => _offset;

        /// <summary>Returns a sub-slice starting at <paramref name="start"/> through the end of this slice.</summary>
        public ByteSlice Slice(int start)
        {
            if ((uint)start > (uint)_length) throw new ArgumentOutOfRangeException(nameof(start));
            return new ByteSlice(_array, _offset + start, _length - start);
        }

        /// <summary>Returns a sub-slice starting at <paramref name="start"/> with <paramref name="length"/> bytes.</summary>
        public ByteSlice Slice(int start, int length)
        {
            if ((uint)start > (uint)_length || (uint)length > (uint)(_length - start))
                throw new ArgumentOutOfRangeException(nameof(length));
            return new ByteSlice(_array, _offset + start, length);
        }

        /// <summary>Zeroes every byte in this slice.</summary>
        public void Clear()
        {
            if (_length > 0 && _array != null)
            {
                Array.Clear(_array, _offset, _length);
            }
        }

        /// <summary>Fills every byte in this slice with <paramref name="value"/>.</summary>
        public void Fill(byte value)
        {
            if (_length == 0 || _array == null) return;
            for (int i = 0; i < _length; i++)
            {
                _array[_offset + i] = value;
            }
        }

        /// <summary>Copies the contents of this slice into <paramref name="destination"/>.</summary>
        public void CopyTo(ByteSlice destination)
        {
            if (_length == 0) return;
            if (_length > destination._length)
                throw new ArgumentException("Destination slice is too short.", nameof(destination));
            Buffer.BlockCopy(_array!, _offset, destination._array!, destination._offset, _length);
        }

        /// <summary>Returns the zero-based index of the first occurrence of <paramref name="value"/>, or <c>-1</c>.</summary>
        public int IndexOf(byte value)
        {
            if (_length == 0 || _array == null) return -1;
            int idx = Array.IndexOf(_array, value, _offset, _length);
            return idx < 0 ? -1 : idx - _offset;
        }

        /// <summary>Returns the zero-based index of the first occurrence of the subsequence <paramref name="value"/>, or <c>-1</c>.</summary>
        public int IndexOf(ReadOnlyByteSlice value) =>
            ((ReadOnlyByteSlice)this).IndexOf(value);

        /// <summary>Determines whether this slice contains the exact same byte sequence as <paramref name="other"/>.</summary>
        public bool SequenceEqual(ReadOnlyByteSlice other) =>
            ((ReadOnlyByteSlice)this).SequenceEqual(other);

        /// <summary>Copies the contents of this slice into a newly allocated <see cref="byte"/> array.</summary>
        public byte[] ToArray()
        {
            if (_length == 0) return ArrayCompat.EmptyBytes;
            byte[] copy = new byte[_length];
            Buffer.BlockCopy(_array!, _offset, copy, 0, _length);
            return copy;
        }

        /// <summary>Implicitly wraps a <see cref="byte"/> array as a <see cref="ByteSlice"/>.</summary>
        public static implicit operator ByteSlice(byte[]? array) => new ByteSlice(array);

        /// <summary>Implicitly wraps an <see cref="ArraySegment{T}"/> as a <see cref="ByteSlice"/>.</summary>
        public static implicit operator ByteSlice(ArraySegment<byte> segment) => new ByteSlice(segment);

        /// <summary>Implicitly views a writable <see cref="ByteSlice"/> as a <see cref="ReadOnlyByteSlice"/>.</summary>
        public static implicit operator ReadOnlyByteSlice(ByteSlice slice) =>
            new ReadOnlyByteSlice(slice._array, slice._offset, slice._length);
    }

    /// <summary>
    /// Read-only contiguous slice over a managed <see cref="byte"/> array used on <c>net40</c>
    /// where <c>System.ReadOnlySpan&lt;byte&gt;</c> and <c>System.ReadOnlyMemory&lt;byte&gt;</c> are unavailable.
    /// </summary>
    public readonly struct ReadOnlyByteSlice
    {
        private readonly byte[]? _array;
        private readonly int _offset;
        private readonly int _length;

        /// <summary>Gets an empty <see cref="ReadOnlyByteSlice"/>.</summary>
        public static ReadOnlyByteSlice Empty => default;

        /// <summary>Initializes a <see cref="ReadOnlyByteSlice"/> covering the entire <paramref name="array"/>.</summary>
        public ReadOnlyByteSlice(byte[]? array)
        {
            if (array == null || array.Length == 0)
            {
                _array = null;
                _offset = 0;
                _length = 0;
            }
            else
            {
                _array = array;
                _offset = 0;
                _length = array.Length;
            }
        }

        /// <summary>Initializes a <see cref="ReadOnlyByteSlice"/> over a sub-range of <paramref name="array"/>.</summary>
        public ReadOnlyByteSlice(byte[]? array, int start, int length)
        {
            if (array == null)
            {
                if (start != 0 || length != 0) throw new ArgumentOutOfRangeException(nameof(start));
                _array = null;
                _offset = 0;
                _length = 0;
                return;
            }

            if ((uint)start > (uint)array.Length || (uint)length > (uint)(array.Length - start))
                throw new ArgumentOutOfRangeException(nameof(length));

            _array = length == 0 ? null : array;
            _offset = length == 0 ? 0 : start;
            _length = length;
        }

        /// <summary>Initializes a <see cref="ReadOnlyByteSlice"/> from an <see cref="ArraySegment{T}"/>.</summary>
        public ReadOnlyByteSlice(ArraySegment<byte> segment)
            : this(segment.Array, segment.Offset, segment.Count)
        {
        }

        /// <summary>Gets the number of bytes in the slice.</summary>
        public int Length => _length;

        /// <summary>Gets whether the slice has zero length.</summary>
        public bool IsEmpty => _length == 0;

        /// <summary>Gets a span view over this slice (returns <c>this</c> on <c>net40</c>).</summary>
        public ReadOnlyByteSlice Span => this;

        /// <summary>Gets the byte at <paramref name="index"/>.</summary>
        public byte this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_length) throw new IndexOutOfRangeException();
                return _array![_offset + index];
            }
        }

        internal byte[]? RawArray => _array;
        internal int RawOffset => _offset;

        /// <summary>Returns a sub-slice starting at <paramref name="start"/> through the end of this slice.</summary>
        public ReadOnlyByteSlice Slice(int start)
        {
            if ((uint)start > (uint)_length) throw new ArgumentOutOfRangeException(nameof(start));
            return new ReadOnlyByteSlice(_array, _offset + start, _length - start);
        }

        /// <summary>Returns a sub-slice starting at <paramref name="start"/> with <paramref name="length"/> bytes.</summary>
        public ReadOnlyByteSlice Slice(int start, int length)
        {
            if ((uint)start > (uint)_length || (uint)length > (uint)(_length - start))
                throw new ArgumentOutOfRangeException(nameof(length));
            return new ReadOnlyByteSlice(_array, _offset + start, length);
        }

        /// <summary>Returns the zero-based index of the first occurrence of <paramref name="value"/>, or <c>-1</c>.</summary>
        public int IndexOf(byte value)
        {
            if (_length == 0 || _array == null) return -1;
            int idx = Array.IndexOf(_array, value, _offset, _length);
            return idx < 0 ? -1 : idx - _offset;
        }

        /// <summary>Returns the zero-based index of the first occurrence of the subsequence <paramref name="value"/>, or <c>-1</c>.</summary>
        public int IndexOf(ReadOnlyByteSlice value)
        {
            if (value._length == 0) return 0;
            if (value._length > _length || _array == null || value._array == null) return -1;

            byte first = value._array[value._offset];
            int limit = _length - value._length;
            for (int i = 0; i <= limit; i++)
            {
                if (_array[_offset + i] != first) continue;
                bool match = true;
                for (int j = 1; j < value._length; j++)
                {
                    if (_array[_offset + i + j] != value._array[value._offset + j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match) return i;
            }
            return -1;
        }

        /// <summary>Determines whether this slice contains the exact same byte sequence as <paramref name="other"/>.</summary>
        public bool SequenceEqual(ReadOnlyByteSlice other)
        {
            if (_length != other._length) return false;
            for (int i = 0; i < _length; i++)
            {
                if (_array![_offset + i] != other._array![other._offset + i])
                    return false;
            }
            return true;
        }

        /// <summary>Copies the contents of this slice into <paramref name="destination"/>.</summary>
        public void CopyTo(ByteSlice destination)
        {
            if (_length == 0) return;
            if (_length > destination.Length)
                throw new ArgumentException("Destination slice is too short.", nameof(destination));
            Buffer.BlockCopy(_array!, _offset, destination.RawArray!, destination.RawOffset, _length);
        }

        /// <summary>Copies the contents of this slice into a newly allocated <see cref="byte"/> array.</summary>
        public byte[] ToArray()
        {
            if (_length == 0) return ArrayCompat.EmptyBytes;
            byte[] copy = new byte[_length];
            Buffer.BlockCopy(_array!, _offset, copy, 0, _length);
            return copy;
        }

        /// <summary>Implicitly wraps a <see cref="byte"/> array as a <see cref="ReadOnlyByteSlice"/>.</summary>
        public static implicit operator ReadOnlyByteSlice(byte[]? array) => new ReadOnlyByteSlice(array);

        /// <summary>Implicitly wraps an <see cref="ArraySegment{T}"/> as a <see cref="ReadOnlyByteSlice"/>.</summary>
        public static implicit operator ReadOnlyByteSlice(ArraySegment<byte> segment) => new ReadOnlyByteSlice(segment);
    }

    /// <summary>Extension helpers providing <c>AsSpan</c> and <c>AsMemory</c> over <see cref="byte"/> arrays on <c>net40</c>.</summary>
    public static class ByteArraySliceExtensions
    {
        /// <summary>Creates a <see cref="ByteSlice"/> covering <paramref name="array"/>.</summary>
        public static ByteSlice AsSpan(this byte[]? array) => new ByteSlice(array);

        /// <summary>Creates a <see cref="ByteSlice"/> starting at <paramref name="start"/>.</summary>
        public static ByteSlice AsSpan(this byte[]? array, int start) =>
            array == null ? ByteSlice.Empty : new ByteSlice(array, start, array.Length - start);

        /// <summary>Creates a <see cref="ByteSlice"/> starting at <paramref name="start"/> with <paramref name="length"/> bytes.</summary>
        public static ByteSlice AsSpan(this byte[]? array, int start, int length) =>
            new ByteSlice(array, start, length);

        /// <summary>Creates a <see cref="ReadOnlyByteSlice"/> covering <paramref name="array"/>.</summary>
        public static ReadOnlyByteSlice AsMemory(this byte[]? array) => new ReadOnlyByteSlice(array);

        /// <summary>Creates a <see cref="ReadOnlyByteSlice"/> starting at <paramref name="start"/> with <paramref name="length"/> bytes.</summary>
        public static ReadOnlyByteSlice AsMemory(this byte[]? array, int start, int length) =>
            new ReadOnlyByteSlice(array, start, length);
    }
}
