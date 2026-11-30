using System.Numerics;
using System.Text;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

/// <summary>
/// A DynamoDB number: up to 38 significant digits and a decimal exponent, never a binary float.
/// The value is <c>Mantissa * 10^Exponent</c> with trailing zeros removed, so equal numbers have one form.
/// </summary>
internal readonly struct DNumber : IComparable<DNumber>, IEquatable<DNumber>
{
    public const int MaxDigits = 38;
    public BigInteger Mantissa { get; }
    public int Exponent { get; }

    private DNumber(BigInteger mantissa, int exponent)
    {
        if (mantissa.IsZero) { Mantissa = BigInteger.Zero; Exponent = 0; return; }
        while (mantissa % 10 == 0) { mantissa /= 10; exponent++; }
        Mantissa = mantissa;
        Exponent = exponent;
    }

    public static DNumber Zero => default;
    public static DNumber From(long value) => new(value, 0);
    public int Sign => Mantissa.Sign;
    public int Digits => Mantissa.IsZero ? 0 : BigInteger.Abs(Mantissa).ToString().Length;

    /// <summary>The value is 0.DIGITS * 10^AdjustedExponent.</summary>
    public int AdjustedExponent => Digits + Exponent;

    public static DNumber Parse(string text)
    {
        if (!TryParse(text, out var value, out var error)) throw AwsException.Invalid(error!);
        return value;
    }

    public static bool TryParse(string text, out DNumber value, out string? error)
    {
        value = default;
        error = null;
        var i = 0;
        var negative = false;
        if (i < text.Length && (text[i] is '+' or '-')) { negative = text[i] == '-'; i++; }
        var digits = new StringBuilder();
        var fraction = 0;
        var seenPoint = false;
        var any = false;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (c is >= '0' and <= '9') { digits.Append(c); any = true; if (seenPoint) fraction++; }
            else if (c == '.' && !seenPoint) seenPoint = true;
            else break;
        }
        long exponent = 0;
        if (i < text.Length && (text[i] is 'e' or 'E'))
        {
            i++;
            var expNegative = false;
            if (i < text.Length && (text[i] is '+' or '-')) { expNegative = text[i] == '-'; i++; }
            var start = i;
            while (i < text.Length && text[i] is >= '0' and <= '9') i++;
            if (i == start || i - start > 9) { error = $"The parameter cannot be converted to a numeric value: {Trim(text)}"; return false; }
            exponent = long.Parse(text.AsSpan(start, i - start));
            if (expNegative) exponent = -exponent;
        }
        if (!any || i != text.Length) { error = $"The parameter cannot be converted to a numeric value: {Trim(text)}"; return false; }
        var mantissa = BigInteger.Parse(digits.ToString());
        if (negative) mantissa = -mantissa;
        var number = new DNumber(mantissa, (int)(exponent - fraction));
        if (number.Digits > MaxDigits) { error = "Attempting to store a number with more than 38 significant digits."; return false; }
        if (number.Sign != 0)
        {
            if (number.AdjustedExponent - 1 > 125) { error = "Number overflow. Attempting to store a number with magnitude larger than supported range"; return false; }
            if (number.AdjustedExponent - 1 < -130) { error = "Number underflow. Attempting to store a number with magnitude smaller than supported range"; return false; }
        }
        value = number;
        return true;
    }

    private static string Trim(string text) => text.Length > 100 ? text[..100] : text;

    /// <summary>Exact sum or difference, rounded to 38 significant digits like the service does.</summary>
    public static DNumber Add(DNumber a, DNumber b, bool subtract)
    {
        var bm = subtract ? -b.Mantissa : b.Mantissa;
        if (a.Mantissa.IsZero) return Round(new DNumber(bm, b.Exponent));
        if (b.Mantissa.IsZero) return a;
        var exponent = Math.Min(a.Exponent, b.Exponent);
        var sum = a.Mantissa * BigInteger.Pow(10, a.Exponent - exponent) + bm * BigInteger.Pow(10, b.Exponent - exponent);
        return Round(new DNumber(sum, exponent));
    }

    private static DNumber Round(DNumber n)
    {
        if (n.Digits > MaxDigits)
        {
            var drop = n.Digits - MaxDigits;
            var divisor = BigInteger.Pow(10, drop);
            var quotient = BigInteger.DivRem(BigInteger.Abs(n.Mantissa), divisor, out var rest);
            var twice = rest * 2;
            if (twice > divisor || (twice == divisor && !quotient.IsEven)) quotient++;
            n = new DNumber(n.Sign < 0 ? -quotient : quotient, n.Exponent + drop);
        }
        if (n.Sign != 0)
        {
            if (n.AdjustedExponent - 1 > 125) throw AwsException.Invalid("Number overflow. Attempting to store a number with magnitude larger than supported range");
            if (n.AdjustedExponent - 1 < -130) throw AwsException.Invalid("Number underflow. Attempting to store a number with magnitude smaller than supported range");
        }
        return n;
    }

    public int CompareTo(DNumber other)
    {
        if (Sign != other.Sign) return Sign.CompareTo(other.Sign);
        if (Sign == 0) return 0;
        if (AdjustedExponent != other.AdjustedExponent) return AdjustedExponent.CompareTo(other.AdjustedExponent) * Sign;
        var exponent = Math.Min(Exponent, other.Exponent);
        return (Mantissa * BigInteger.Pow(10, Exponent - exponent)).CompareTo(other.Mantissa * BigInteger.Pow(10, other.Exponent - exponent));
    }

    public bool Equals(DNumber other) => Mantissa == other.Mantissa && Exponent == other.Exponent;
    public override bool Equals(object? obj) => obj is DNumber n && Equals(n);
    public override int GetHashCode() => HashCode.Combine(Mantissa, Exponent);

    public override string ToString()
    {
        if (Sign == 0) return "0";
        var digits = BigInteger.Abs(Mantissa).ToString();
        var sign = Sign < 0 ? "-" : "";
        var adjusted = AdjustedExponent;
        if (Exponent >= 0 && adjusted <= MaxDigits) return sign + digits + new string('0', Exponent);
        if (Exponent < 0 && adjusted > -7)
        {
            if (adjusted > 0) return sign + digits[..adjusted] + "." + digits[adjusted..];
            return sign + "0." + new string('0', -adjusted) + digits;
        }
        var scientific = adjusted - 1;
        return sign + digits[0] + (digits.Length > 1 ? "." + digits[1..] : "") + "E" + (scientific < 0 ? "-" : "+") + Math.Abs(scientific);
    }

    /// <summary>Bytes whose unsigned order equals the numeric order. Self delimiting.</summary>
    public byte[] OrderKey()
    {
        if (Sign == 0) return [0x02];
        var digits = BigInteger.Abs(Mantissa).ToString();
        var bytes = new List<byte>(digits.Length + 4);
        var biased = AdjustedExponent + 1000;
        bytes.Add((byte)(biased >> 8));
        bytes.Add((byte)biased);
        foreach (var d in digits) bytes.Add((byte)(d - '0' + 1));
        bytes.Add(0);
        if (Sign > 0) return [0x03, .. bytes];
        return [0x01, .. bytes.Select(b => (byte)~b)];
    }

    public static bool operator <(DNumber a, DNumber b) => a.CompareTo(b) < 0;
    public static bool operator >(DNumber a, DNumber b) => a.CompareTo(b) > 0;
    public static bool operator <=(DNumber a, DNumber b) => a.CompareTo(b) <= 0;
    public static bool operator >=(DNumber a, DNumber b) => a.CompareTo(b) >= 0;
}
