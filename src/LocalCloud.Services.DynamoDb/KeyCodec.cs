using System.Text;

namespace LocalCloud.Services.DynamoDb;

/// <summary>
/// Turns key values into bytes whose unsigned order equals the order DynamoDB gives the values, so the
/// storage engine can answer a key range with an ordinary index range scan.
/// </summary>
internal static class KeyCodec
{
    public static byte[] Encode(DValue value) => value.Type switch
    {
        DT.S => Escaped(Encoding.UTF8.GetBytes(value.Str), true),
        DT.B => Escaped(value.Bin, true),
        DT.N => value.Num.OrderKey(),
        _ => throw new InvalidOperationException("Only strings, numbers and binary values can be keys."),
    };

    /// <summary>The bytes of a string or binary prefix, without terminator, so begins_with is a byte range.</summary>
    public static byte[] Prefix(DValue value) => Escaped(value.Type == DT.S ? Encoding.UTF8.GetBytes(value.Str) : value.Bin, false);

    private static byte[] Escaped(byte[] raw, bool terminate)
    {
        var bytes = new List<byte>(raw.Length + 2);
        foreach (var b in raw)
        {
            bytes.Add(b);
            if (b == 0) bytes.Add(0xFF);
        }
        if (terminate) { bytes.Add(0); bytes.Add(1); }
        return [.. bytes];
    }

    /// <summary>The smallest byte string greater than every string that starts with the prefix, or null when none exists.</summary>
    public static byte[]? After(byte[] prefix)
    {
        var copy = (byte[])prefix.Clone();
        for (var i = copy.Length - 1; i >= 0; i--)
        {
            if (copy[i] == 0xFF) continue;
            copy[i]++;
            return copy[..(i + 1)];
        }
        return null;
    }
}
