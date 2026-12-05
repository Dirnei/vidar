using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vidar.Core.Wire;

public enum CapabilityValueKind { None, Number, Boolean, Text, Object, List }

/// <summary>
/// The value of a command or of a reported state: a number, a boolean, a text, an object of named
/// fields, a list, or no value at all (a trigger). Closed and immutable. Its JSON form is the
/// natural JSON value (<c>21.5</c>, <c>true</c>, <c>"auto"</c>, <c>{"brightness":50}</c>,
/// <c>[...]</c>, <c>null</c>).
///
/// Every number is a <see cref="double"/>: there is no integer width to match on. Read values
/// through the accessors (<see cref="TryGetNumber"/>, <see cref="AsInt32"/>, ...) and never by
/// matching on a CLR type.
/// </summary>
[JsonConverter(typeof(CapabilityValueJsonConverter))]
public sealed class CapabilityValue : IEquatable<CapabilityValue>
{
    private static readonly IReadOnlyDictionary<string, CapabilityValue> NoFields =
        new Dictionary<string, CapabilityValue>();
    private static readonly IReadOnlyList<CapabilityValue> NoItems = Array.Empty<CapabilityValue>();

    private static readonly CapabilityValue True = new(CapabilityValueKind.Boolean, boolean: true);
    private static readonly CapabilityValue False = new(CapabilityValueKind.Boolean, boolean: false);

    /// <summary>No value: what a trigger command carries, and what a null reports as.</summary>
    public static CapabilityValue None { get; } = new(CapabilityValueKind.None);

    private readonly double _number;
    private readonly bool _boolean;
    private readonly string? _text;
    private readonly IReadOnlyDictionary<string, CapabilityValue>? _fields;
    private readonly IReadOnlyList<CapabilityValue>? _items;

    private CapabilityValue(CapabilityValueKind kind, double number = 0, bool boolean = false,
        string? text = null, IReadOnlyDictionary<string, CapabilityValue>? fields = null,
        IReadOnlyList<CapabilityValue>? items = null)
    {
        Kind = kind;
        _number = number;
        _boolean = boolean;
        _text = text;
        _fields = fields;
        _items = items;
    }

    public CapabilityValueKind Kind { get; }

    public bool IsNone => Kind == CapabilityValueKind.None;

    public static CapabilityValue Number(double value) => new(CapabilityValueKind.Number, number: value);

    public static CapabilityValue Boolean(bool value) => value ? True : False;

    public static CapabilityValue Text(string value) =>
        new(CapabilityValueKind.Text, text: value ?? throw new ArgumentNullException(nameof(value)));

    public static CapabilityValue Object(IEnumerable<KeyValuePair<string, CapabilityValue>> fields)
    {
        var copy = new Dictionary<string, CapabilityValue>();
        foreach (var (key, value) in fields) copy[key] = value ?? None;
        return new CapabilityValue(CapabilityValueKind.Object, fields: copy);
    }

    public static CapabilityValue List(IEnumerable<CapabilityValue> items) =>
        new(CapabilityValueKind.List, items: items.Select(i => i ?? None).ToArray());

    public static implicit operator CapabilityValue(bool value) => Boolean(value);
    public static implicit operator CapabilityValue(double value) => Number(value);
    public static implicit operator CapabilityValue(int value) => Number(value);
    public static implicit operator CapabilityValue(long value) => Number(value);
    public static implicit operator CapabilityValue(string? value) => value is null ? None : Text(value);

    /// <summary>
    /// Builds a value from whatever a mapper, a JSON body or a stored document holds: a boxed
    /// number of any width, a boolean, a string, a <see cref="JsonElement"/>, a dictionary keyed by
    /// strings, a sequence, or null. Anything else is not a capability value and throws an
    /// <see cref="ArgumentException"/> naming the CLR type.
    /// </summary>
    public static CapabilityValue From(object? value)
    {
        switch (value)
        {
            case null: return None;
            case CapabilityValue v: return v;
            case bool b: return Boolean(b);
            case string s: return Text(s);
            case double d: return Number(d);
            case float f: return Number(f);
            case decimal m: return Number((double)m);
            case int i: return Number(i);
            case long l: return Number(l);
            case short sh: return Number(sh);
            case byte by: return Number(by);
            case sbyte sb: return Number(sb);
            case ushort us: return Number(us);
            case uint ui: return Number(ui);
            case ulong ul: return Number(ul);
            case JsonElement el: return FromJson(el);
            case IEnumerable<KeyValuePair<string, CapabilityValue>> typed: return Object(typed);
            case IEnumerable<KeyValuePair<string, object>> fields:
                return Object(fields.Select(kv => KeyValuePair.Create(kv.Key, From(kv.Value))));
            case IDictionary dictionary:
                var converted = new Dictionary<string, CapabilityValue>();
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (entry.Key is not string key) throw Unsupported(value);
                    converted[key] = From(entry.Value);
                }
                return Object(converted);
            case IEnumerable sequence:
                var items = new List<CapabilityValue>();
                foreach (var item in sequence) items.Add(From(item));
                return List(items);
            default: throw Unsupported(value);
        }
    }

    private static ArgumentException Unsupported(object value) =>
        new($"A capability value cannot be built from {value.GetType().FullName}. Supported: " +
            "numbers, booleans, strings, dictionaries keyed by strings, sequences and null.", nameof(value));

    private static CapabilityValue FromJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number: return Number(element.GetDouble());
            case JsonValueKind.True: return True;
            case JsonValueKind.False: return False;
            case JsonValueKind.String: return Text(element.GetString() ?? "");
            case JsonValueKind.Object:
                return Object(element.EnumerateObject()
                    .Select(p => KeyValuePair.Create(p.Name, FromJson(p.Value))));
            case JsonValueKind.Array: return List(element.EnumerateArray().Select(FromJson));
            default: return None;
        }
    }

    /// <summary>
    /// The plain CLR form for storage and JSON: <see cref="double"/>, <see cref="bool"/>,
    /// <see cref="string"/>, <c>Dictionary&lt;string, object&gt;</c>, <c>List&lt;object&gt;</c> or null.
    /// </summary>
    public object? ToObject()
    {
        switch (Kind)
        {
            case CapabilityValueKind.Number: return _number;
            case CapabilityValueKind.Boolean: return _boolean;
            case CapabilityValueKind.Text: return _text;
            case CapabilityValueKind.Object:
                var dict = new Dictionary<string, object>();
                foreach (var (key, value) in _fields!) dict[key] = value.ToObject()!;
                return dict;
            case CapabilityValueKind.List:
                return _items!.Select(i => i.ToObject()!).ToList();
            default: return null;
        }
    }

    public bool TryGetNumber(out double number)
    {
        number = _number;
        return Kind == CapabilityValueKind.Number;
    }

    public bool TryGetBoolean(out bool boolean)
    {
        boolean = _boolean;
        return Kind == CapabilityValueKind.Boolean;
    }

    public bool TryGetText([NotNullWhen(true)] out string? text)
    {
        text = _text;
        return Kind == CapabilityValueKind.Text;
    }

    /// <summary>The field <paramref name="name"/> of an object value.</summary>
    public bool TryGetField(string name, [NotNullWhen(true)] out CapabilityValue? field)
    {
        field = null;
        return Kind == CapabilityValueKind.Object && _fields!.TryGetValue(name, out field);
    }

    /// <summary>The fields of an object value; empty for every other kind.</summary>
    public IReadOnlyDictionary<string, CapabilityValue> Fields => _fields ?? NoFields;

    /// <summary>The items of a list value; empty for every other kind.</summary>
    public IReadOnlyList<CapabilityValue> Items => _items ?? NoItems;

    /// <summary>A number rounded to the nearest integer; null when the value is not a number.</summary>
    public int? AsInt32()
    {
        if (Kind != CapabilityValueKind.Number || double.IsNaN(_number)) return null;
        return (int)Math.Clamp(Math.Round(_number), int.MinValue, int.MaxValue);
    }

    public bool Equals(CapabilityValue? other)
    {
        if (other is null || other.Kind != Kind) return false;
        switch (Kind)
        {
            case CapabilityValueKind.Number: return _number.Equals(other._number);
            case CapabilityValueKind.Boolean: return _boolean == other._boolean;
            case CapabilityValueKind.Text: return string.Equals(_text, other._text, StringComparison.Ordinal);
            case CapabilityValueKind.Object:
                if (_fields!.Count != other._fields!.Count) return false;
                foreach (var (key, value) in _fields)
                    if (!other._fields.TryGetValue(key, out var theirs) || !value.Equals(theirs)) return false;
                return true;
            case CapabilityValueKind.List: return _items!.SequenceEqual(other._items!);
            default: return true;
        }
    }

    public override bool Equals(object? obj) => Equals(obj as CapabilityValue);

    public override int GetHashCode() => Kind switch
    {
        CapabilityValueKind.Number => _number.GetHashCode(),
        CapabilityValueKind.Boolean => _boolean.GetHashCode(),
        CapabilityValueKind.Text => _text!.GetHashCode(),
        CapabilityValueKind.Object => _fields!.Count,
        CapabilityValueKind.List => _items!.Count,
        _ => 0,
    };

    public static bool operator ==(CapabilityValue? left, CapabilityValue? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(CapabilityValue? left, CapabilityValue? right) => !(left == right);

    /// <summary>For logs: text as it is, everything else in its JSON form.</summary>
    public override string ToString() => Kind switch
    {
        CapabilityValueKind.Text => _text!,
        CapabilityValueKind.Number => _number.ToString("R", CultureInfo.InvariantCulture),
        CapabilityValueKind.Boolean => _boolean ? "true" : "false",
        CapabilityValueKind.None => "null",
        _ => JsonSerializer.Serialize(this),
    };
}

/// <summary>Writes a <see cref="CapabilityValue"/> as its natural JSON value and reads it back.</summary>
public sealed class CapabilityValueJsonConverter : JsonConverter<CapabilityValue>
{
    // null is a value of its own (None), so the converter must see it in both directions.
    public override bool HandleNull => true;

    public override CapabilityValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null: return CapabilityValue.None;
            case JsonTokenType.True: return true;
            case JsonTokenType.False: return false;
            case JsonTokenType.Number: return reader.GetDouble();
            case JsonTokenType.String: return CapabilityValue.Text(reader.GetString() ?? "");
            case JsonTokenType.StartObject:
                var fields = new Dictionary<string, CapabilityValue>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    var name = reader.GetString()!;
                    reader.Read();
                    fields[name] = Read(ref reader, typeToConvert, options);
                }
                return CapabilityValue.Object(fields);
            case JsonTokenType.StartArray:
                var items = new List<CapabilityValue>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    items.Add(Read(ref reader, typeToConvert, options));
                return CapabilityValue.List(items);
            default:
                throw new JsonException($"Unexpected token {reader.TokenType} in a capability value.");
        }
    }

    public override void Write(Utf8JsonWriter writer, CapabilityValue? value, JsonSerializerOptions options)
    {
        switch (value?.Kind)
        {
            case CapabilityValueKind.Number:
                value.TryGetNumber(out var number);
                // JSON has no NaN or infinity; such a reading carries no usable value.
                if (double.IsFinite(number)) writer.WriteNumberValue(number);
                else writer.WriteNullValue();
                break;
            case CapabilityValueKind.Boolean:
                value.TryGetBoolean(out var boolean);
                writer.WriteBooleanValue(boolean);
                break;
            case CapabilityValueKind.Text:
                value.TryGetText(out var text);
                writer.WriteStringValue(text);
                break;
            case CapabilityValueKind.Object:
                writer.WriteStartObject();
                foreach (var (key, field) in value.Fields)
                {
                    writer.WritePropertyName(key);
                    Write(writer, field, options);
                }
                writer.WriteEndObject();
                break;
            case CapabilityValueKind.List:
                writer.WriteStartArray();
                foreach (var item in value.Items) Write(writer, item, options);
                writer.WriteEndArray();
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }
}
