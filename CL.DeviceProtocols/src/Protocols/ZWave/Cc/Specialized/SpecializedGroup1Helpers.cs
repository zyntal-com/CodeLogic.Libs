using System.Collections;
using System.Globalization;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;

// Helpers shared by the barrier, covering, lock, keypad and credential CCs of this folder.
internal static class Sg1
{
    /// <summary>Reads the node's stored values given to a setter (null for everything when there are none).</summary>
    public static Func<ValueId, object?> Stored(ValueSetOptions options) =>
        id => options.StoredValues is { } values && values.TryGetValue(id, out var v) ? v : null;

    /// <summary>A number given to a setter as a byte in a range; a plain cast would wrap 256 around to 0.</summary>
    public static byte ToByte(object? value, string name, int min = 0, int max = 255) => (byte)InRange(Cch.ToNumber(value), name, min, max);

    /// <summary>Checks the range of a number and rounds it.</summary>
    public static int InRange(double value, string name, int min, int max)
    {
        var rounded = Math.Round(value);
        if (!(rounded >= min && rounded <= max)) throw new ArgumentException($"{name} must be between {min} and {max}, got {value.ToString(CultureInfo.InvariantCulture)}.");
        return (int)rounded;
    }

    /// <summary>A number given to a setter as a member of a byte enum (zwave-js <c>validateArgs({ strictEnums: true })</c>).</summary>
    public static T ToEnum<T>(object? value, string name) where T : struct, Enum
    {
        var b = ToByte(value, name);
        return Enum.IsDefined(typeof(T), b) ? (T)Enum.ToObject(typeof(T), b) : throw new ArgumentException($"{b} is not a valid {name}.");
    }

    /// <summary>Enum members as numbers: the form lists are stored in, because the network cache only keeps lists of ints.</summary>
    public static int[] Ints<T>(IEnumerable<T> values) where T : struct, Enum =>
        [.. values.Select(v => Convert.ToInt32(v, CultureInfo.InvariantCulture))];

    /// <summary>A stored list of enum members or numbers as enum members, or null when nothing is stored.</summary>
    public static List<T>? Enums<T>(object? stored) where T : struct, Enum =>
        stored is IEnumerable list and not string ? [.. list.Cast<object>().Select(v => (T)Enum.ToObject(typeof(T), v))] : null;

    /// <summary>Clears the values that are stored (zwave-js <c>removeValue</c>); unknown ones are left out instead of being stored as null.</summary>
    public static IEnumerable<ValueUpdate> Clear(IEnumerable<ValueId> ids, Func<ValueId, object?> storedValue) =>
        ids.Where(id => storedValue(id) is not null).Select(id => new ValueUpdate(id, null));

    /// <summary>Encodes a duration for a report; "default" does not exist there and is sent as 0 s (zwave-js <c>serializeReport</c>).</summary>
    public static byte EncodeReport(Duration? duration) => duration is { Kind: not DurationKind.Default } d ? d.Encode() : (byte)0;
}
