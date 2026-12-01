namespace ZwiftKit.Protocol;

/// <summary>Just enough protobuf wire format for the Zwift messages (varints and nested messages).</summary>
public static class Protobuf
{
    public sealed class Writer
    {
        readonly List<byte> _b = new();

        public Writer Raw(params byte[] bytes) { _b.AddRange(bytes); return this; }
        public Writer UInt(int field, ulong value) { Key(field, 0); VarintRaw(value); return this; }
        public Writer SInt(int field, int value) => UInt(field, ZigZag(value));
        public Writer Bool(int field, bool value) => UInt(field, value ? 1u : 0u);

        public Writer Message(int field, Writer message)
        {
            var inner = message.ToArray();
            Key(field, 2);
            VarintRaw((ulong)inner.Length);
            _b.AddRange(inner);
            return this;
        }

        public byte[] ToArray() => _b.ToArray();

        void Key(int field, int wireType) => VarintRaw((ulong)((field << 3) | wireType));

        void VarintRaw(ulong v)
        {
            while (v >= 0x80) { _b.Add((byte)(v | 0x80)); v >>= 7; }
            _b.Add((byte)v);
        }
    }

    /// <summary>A parsed field: <see cref="Varint"/> for wire type 0, <see cref="Bytes"/> for wire type 2.</summary>
    public readonly record struct Field(int Number, int WireType, ulong Varint, byte[] Bytes)
    {
        public int SInt => UnZigZag(Varint);
    }

    /// <summary>Parses a message. Returns false on malformed input or unsupported wire types.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out List<Field> fields)
    {
        fields = new List<Field>();
        int i = 0;
        while (i < data.Length)
        {
            if (!TryReadVarint(data, ref i, out ulong key)) return false;
            int number = (int)(key >> 3), wire = (int)(key & 7);
            switch (wire)
            {
                case 0:
                    if (!TryReadVarint(data, ref i, out ulong v)) return false;
                    fields.Add(new Field(number, 0, v, Array.Empty<byte>()));
                    break;
                case 2:
                    if (!TryReadVarint(data, ref i, out ulong len) || i + (int)len > data.Length) return false;
                    fields.Add(new Field(number, 2, 0, data.Slice(i, (int)len).ToArray()));
                    i += (int)len;
                    break;
                case 1: i += 8; break; // fixed64, skipped
                case 5: i += 4; break; // fixed32, skipped
                default: return false;
            }
        }
        return i == data.Length;
    }

    public static ulong ZigZag(int v) => (uint)((v << 1) ^ (v >> 31));
    public static int UnZigZag(ulong v) => (int)((uint)v >> 1) ^ -(int)((uint)v & 1);

    static bool TryReadVarint(ReadOnlySpan<byte> d, ref int i, out ulong v)
    {
        v = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (i >= d.Length) return false;
            byte b = d[i++];
            v |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
        }
        return false;
    }
}
