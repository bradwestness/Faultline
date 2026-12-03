using System.Text;

namespace Faultline.Network;

/// <summary>
/// RFC 7541 HPACK header block encoder and stateful decoder supporting static table indexing,
/// dynamic table updates, literal representations, and Huffman string decoding.
/// </summary>
public sealed class SimHpackCodec
{
    private const int DefaultMaxDynamicTableSize = 4096;
    private const int EntryOverheadBytes = 32;

    private readonly List<(string Name, string Value)> _dynamicTable = [];
    private int _maxDynamicTableSize = DefaultMaxDynamicTableSize;
    private int _currentDynamicTableSize;

    public static byte[] EncodeHuffman(ReadOnlySpan<byte> raw) => SimHpackTables.EncodeHuffman(raw);

    public static byte[] DecodeHuffman(ReadOnlySpan<byte> encoded) => SimHpackTables.DecodeHuffman(encoded);

    public static byte[] EncodeHeaders(IEnumerable<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var output = new List<byte>(128);

        foreach (var (rawName, value) in headers)
        {
            var name = rawName.ToLowerInvariant();
            var exactIndex = FindStaticExactMatch(name, value);
            if (exactIndex > 0)
            {
                // Indexed Header Field Representation (prefix 1, 7-bit integer).
                EncodeInteger(output, exactIndex, prefixBits: 7, prefixMask: 0x80);
                continue;
            }

            var nameIndex = FindStaticNameMatch(name);
            if (nameIndex > 0)
            {
                // Literal Header Field without Indexing — Indexed Name (prefix 0000, 4-bit integer).
                EncodeInteger(output, nameIndex, prefixBits: 4, prefixMask: 0x00);
                EncodeString(output, value);
            }
            else
            {
                // Literal Header Field without Indexing — New Name.
                output.Add(0x00);
                EncodeString(output, name);
                EncodeString(output, value);
            }
        }

        return [.. output];
    }

    public List<KeyValuePair<string, string>> DecodeHeaders(ReadOnlySpan<byte> block)
    {
        var headers = new List<KeyValuePair<string, string>>();
        var offset = 0;

        while (offset < block.Length)
        {
            var first = block[offset];

            if ((first & 0x80) != 0)
            {
                // Indexed Header Field Representation.
                var index = DecodeInteger(block, ref offset, prefixBits: 7);
                var (name, value) = GetIndexedEntry(index);
                headers.Add(new KeyValuePair<string, string>(name, value));
            }
            else if ((first & 0x40) != 0)
            {
                // Literal Header Field with Incremental Indexing.
                var (name, value) = DecodeLiteral(block, ref offset, prefixBits: 6);
                AddToDynamicTable(name, value);
                headers.Add(new KeyValuePair<string, string>(name, value));
            }
            else if ((first & 0x20) != 0)
            {
                // Dynamic Table Size Update.
                var newSize = DecodeInteger(block, ref offset, prefixBits: 5);
                UpdateDynamicTableMaxSize(newSize);
            }
            else
            {
                // Literal Header Field without Indexing (0000xxxx) or Never Indexed (0001xxxx).
                var (name, value) = DecodeLiteral(block, ref offset, prefixBits: 4);
                headers.Add(new KeyValuePair<string, string>(name, value));
            }
        }

        return headers;
    }

    private (string Name, string Value) DecodeLiteral(ReadOnlySpan<byte> block, ref int offset, int prefixBits)
    {
        var nameIndex = DecodeInteger(block, ref offset, prefixBits);
        var name = nameIndex > 0 ? GetIndexedEntry(nameIndex).Name : DecodeString(block, ref offset);
        var value = DecodeString(block, ref offset);
        return (name, value);
    }

    private (string Name, string Value) GetIndexedEntry(int index)
    {
        if (index <= 0)
        {
            throw new InvalidDataException($"Invalid HPACK header index {index}.");
        }

        if (index < SimHpackTables.StaticTable.Length)
        {
            return SimHpackTables.StaticTable[index];
        }

        var dynamicIndex = index - SimHpackTables.StaticTable.Length;
        if (dynamicIndex < _dynamicTable.Count)
        {
            return _dynamicTable[dynamicIndex];
        }

        throw new InvalidDataException($"HPACK header index {index} out of range.");
    }

    private void AddToDynamicTable(string name, string value)
    {
        var entrySize = Encoding.UTF8.GetByteCount(name) + Encoding.UTF8.GetByteCount(value) + EntryOverheadBytes;
        while (_dynamicTable.Count > 0 && _currentDynamicTableSize + entrySize > _maxDynamicTableSize)
        {
            EvictOldest();
        }

        if (entrySize <= _maxDynamicTableSize)
        {
            _dynamicTable.Insert(0, (name, value));
            _currentDynamicTableSize += entrySize;
        }
    }

    private void UpdateDynamicTableMaxSize(int newMaxSize)
    {
        _maxDynamicTableSize = newMaxSize;
        while (_dynamicTable.Count > 0 && _currentDynamicTableSize > _maxDynamicTableSize)
        {
            EvictOldest();
        }
    }

    private void EvictOldest()
    {
        var last = _dynamicTable[^1];
        _dynamicTable.RemoveAt(_dynamicTable.Count - 1);
        _currentDynamicTableSize -= Encoding.UTF8.GetByteCount(last.Name) + Encoding.UTF8.GetByteCount(last.Value) + EntryOverheadBytes;
    }

    private static int FindStaticExactMatch(string name, string value)
    {
        for (var i = 1; i < SimHpackTables.StaticTable.Length; i++)
        {
            var entry = SimHpackTables.StaticTable[i];
            if (string.Equals(entry.Name, name, StringComparison.Ordinal)
                && string.Equals(entry.Value, value, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return 0;
    }

    private static int FindStaticNameMatch(string name)
    {
        for (var i = 1; i < SimHpackTables.StaticTable.Length; i++)
        {
            if (string.Equals(SimHpackTables.StaticTable[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return 0;
    }

    private static void EncodeInteger(List<byte> output, int value, int prefixBits, byte prefixMask)
    {
        var maxPrefix = (1 << prefixBits) - 1;
        if (value < maxPrefix)
        {
#pragma warning disable FE0415 // Bounded by maxPrefix (< 256)
            output.Add((byte)(prefixMask | value));
#pragma warning restore FE0415
            return;
        }

#pragma warning disable FE0415 // Bounded by maxPrefix (< 256)
        output.Add((byte)(prefixMask | maxPrefix));
#pragma warning restore FE0415
        value -= maxPrefix;
        while (value >= 128)
        {
            output.Add(checked((byte)((value & 0x7F) | 0x80)));
            value >>= 7;
        }

#pragma warning disable FE0415 // Remaining value < 128
        output.Add((byte)value);
#pragma warning restore FE0415
    }

    private static int DecodeInteger(ReadOnlySpan<byte> data, ref int offset, int prefixBits)
    {
        if (offset >= data.Length)
        {
            throw new InvalidDataException("Unexpected end of HPACK integer.");
        }

        var maxPrefix = (1 << prefixBits) - 1;
        var value = data[offset++] & maxPrefix;
        if (value < maxPrefix)
        {
            return value;
        }

        var shift = 0;
        while (offset < data.Length)
        {
            var next = data[offset++];
            value += (next & 0x7F) << shift;
            if ((next & 0x80) == 0)
            {
                return value;
            }

            shift += 7;
        }

        throw new InvalidDataException("Truncated HPACK multi-byte integer.");
    }

    private static void EncodeString(List<byte> output, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        EncodeInteger(output, bytes.Length, prefixBits: 7, prefixMask: 0x00);
        output.AddRange(bytes);
    }

    private static string DecodeString(ReadOnlySpan<byte> data, ref int offset)
    {
        if (offset >= data.Length)
        {
            throw new InvalidDataException("Unexpected end of HPACK string.");
        }

        var huffman = (data[offset] & 0x80) != 0;
        var length = DecodeInteger(data, ref offset, prefixBits: 7);
        if (offset + length > data.Length)
        {
            throw new InvalidDataException("Truncated HPACK string payload.");
        }

        var slice = data.Slice(offset, length);
        offset += length;

        if (huffman)
        {
            var decoded = SimHpackTables.DecodeHuffman(slice);
            return Encoding.UTF8.GetString(decoded);
        }

        return Encoding.UTF8.GetString(slice);
    }
}
