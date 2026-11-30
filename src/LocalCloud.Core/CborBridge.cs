using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Core;

/// <summary>
/// Converts between CBOR and JSON nodes for the rpc-v2-cbor protocol, so a service has one handler for both.
/// Byte strings become base64 text. Members whose names are timestamps are written with the epoch tag.
/// </summary>
public static class CborBridge
{
    private const int MaxDepth = 64;

    public static JsonNode? Read(ReadOnlySpan<byte> data)
    {
        var position = 0;
        return ReadItem(data, ref position, 0);
    }

    private static JsonNode? ReadItem(ReadOnlySpan<byte> d, ref int p, int depth)
    {
        if (depth > MaxDepth) throw Bad();
        var first = Next(d, ref p);
        var major = first >> 5;
        var info = first & 31;
        switch (major)
        {
            case 0: return JsonValue.Create(Length(d, ref p, info));
            case 1: return JsonValue.Create(-1 - (long)Length(d, ref p, info));
            case 2: return JsonValue.Create(Convert.ToBase64String(Bytes(d, ref p, info, 2)));
            case 3: return JsonValue.Create(Encoding.UTF8.GetString(Bytes(d, ref p, info, 3)));
            case 4:
            {
                var array = new JsonArray();
                if (info == 31) { while (!Break(d, ref p)) array.Add(ReadItem(d, ref p, depth + 1)); return array; }
                for (var n = Length(d, ref p, info); n > 0; n--) array.Add(ReadItem(d, ref p, depth + 1));
                return array;
            }
            case 5:
            {
                var map = new JsonObject();
                if (info == 31) { while (!Break(d, ref p)) Pair(d, ref p, map, depth); return map; }
                for (var n = Length(d, ref p, info); n > 0; n--) Pair(d, ref p, map, depth);
                return map;
            }
            case 6:
                Length(d, ref p, info);
                return ReadItem(d, ref p, depth + 1);
            default:
                return info switch
                {
                    20 => JsonValue.Create(false),
                    21 => JsonValue.Create(true),
                    22 or 23 => null,
                    25 => JsonValue.Create((double)BinaryPrimitives.ReadHalfBigEndian(Take(d, ref p, 2))),
                    26 => JsonValue.Create((double)BinaryPrimitives.ReadSingleBigEndian(Take(d, ref p, 4))),
                    27 => JsonValue.Create(BinaryPrimitives.ReadDoubleBigEndian(Take(d, ref p, 8))),
                    _ => throw Bad(),
                };
        }
    }

    private static void Pair(ReadOnlySpan<byte> d, ref int p, JsonObject map, int depth)
    {
        var key = ReadItem(d, ref p, depth + 1);
        if (key is not JsonValue v || v.GetValueKind() != JsonValueKind.String) throw Bad();
        map[v.GetValue<string>()] = ReadItem(d, ref p, depth + 1);
    }

    private static byte[] Bytes(ReadOnlySpan<byte> d, ref int p, int info, int major)
    {
        if (info != 31) return Take(d, ref p, checked((int)Length(d, ref p, info))).ToArray();
        var all = new List<byte>();
        while (!Break(d, ref p))
        {
            var head = Next(d, ref p);
            if (head >> 5 != major) throw Bad();
            all.AddRange(Take(d, ref p, checked((int)Length(d, ref p, head & 31))));
        }
        return all.ToArray();
    }

    private static bool Break(ReadOnlySpan<byte> d, ref int p)
    {
        if (p >= d.Length) throw Bad();
        if (d[p] != 0xff) return false;
        p++;
        return true;
    }

    private static ulong Length(ReadOnlySpan<byte> d, ref int p, int info) => info switch
    {
        < 24 => (ulong)info,
        24 => Next(d, ref p),
        25 => BinaryPrimitives.ReadUInt16BigEndian(Take(d, ref p, 2)),
        26 => BinaryPrimitives.ReadUInt32BigEndian(Take(d, ref p, 4)),
        27 => BinaryPrimitives.ReadUInt64BigEndian(Take(d, ref p, 8)),
        _ => throw Bad(),
    };

    private static byte Next(ReadOnlySpan<byte> d, ref int p) => p < d.Length ? d[p++] : throw Bad();

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> d, ref int p, int count)
    {
        if (count < 0 || count > d.Length - p) throw Bad();
        var slice = d.Slice(p, count);
        p += count;
        return slice;
    }

    private static AwsException Bad() => new("SerializationException", "The CBOR body is malformed.");

    public static byte[] Write(JsonNode? node)
    {
        var stream = new MemoryStream();
        WriteItem(stream, node, null);
        return stream.ToArray();
    }

    private static void WriteItem(MemoryStream s, JsonNode? node, string? member)
    {
        switch (node)
        {
            case null: s.WriteByte(0xf6); break;
            case JsonObject o:
                Head(s, 5, (ulong)o.Count);
                foreach (var (k, v) in o) { Text(s, k); WriteItem(s, v, k); }
                break;
            case JsonArray a:
                Head(s, 4, (ulong)a.Count);
                foreach (var v in a) WriteItem(s, v, member);
                break;
            case JsonValue v:
                switch (v.GetValueKind())
                {
                    case JsonValueKind.True: s.WriteByte(0xf5); break;
                    case JsonValueKind.False: s.WriteByte(0xf4); break;
                    case JsonValueKind.String: Text(s, v.GetValue<string>()); break;
                    case JsonValueKind.Number:
                        if (IsTime(member)) { s.WriteByte(0xc1); Double(s, Number(v)); }
                        else if (v.TryGetValue<long>(out var l)) Integer(s, l);
                        else if (v.TryGetValue<int>(out var i)) Integer(s, i);
                        else Double(s, Number(v));
                        break;
                    default: s.WriteByte(0xf6); break;
                }
                break;
        }
    }

    private static double Number(JsonValue v) => double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
    private static bool IsTime(string? name) => name is not null && (name.EndsWith("Timestamp", StringComparison.Ordinal) || name.EndsWith("Timestamps", StringComparison.Ordinal) || name.EndsWith("Time", StringComparison.Ordinal) || name.EndsWith("Date", StringComparison.Ordinal) || name.EndsWith("LastModified", StringComparison.Ordinal));
    private static void Integer(MemoryStream s, long v) { if (v >= 0) Head(s, 0, (ulong)v); else Head(s, 1, (ulong)(-1 - v)); }

    private static void Double(MemoryStream s, double v)
    {
        s.WriteByte(0xfb);
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, v);
        s.Write(bytes);
    }

    private static void Text(MemoryStream s, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Head(s, 3, (ulong)bytes.Length);
        s.Write(bytes);
    }

    private static void Head(MemoryStream s, int major, ulong value)
    {
        Span<byte> bytes = stackalloc byte[9];
        int count;
        if (value < 24) { bytes[0] = (byte)(major << 5 | (int)value); count = 1; }
        else if (value <= byte.MaxValue) { bytes[0] = (byte)(major << 5 | 24); bytes[1] = (byte)value; count = 2; }
        else if (value <= ushort.MaxValue) { bytes[0] = (byte)(major << 5 | 25); BinaryPrimitives.WriteUInt16BigEndian(bytes[1..], (ushort)value); count = 3; }
        else if (value <= uint.MaxValue) { bytes[0] = (byte)(major << 5 | 26); BinaryPrimitives.WriteUInt32BigEndian(bytes[1..], (uint)value); count = 5; }
        else { bytes[0] = (byte)(major << 5 | 27); BinaryPrimitives.WriteUInt64BigEndian(bytes[1..], value); count = 9; }
        s.Write(bytes[..count]);
    }
}
