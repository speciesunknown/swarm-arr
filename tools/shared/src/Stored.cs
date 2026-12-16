using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Json;

namespace Arr;

/// <summary>
/// A record's values as they're stored: JSON (UTF-8) keyed by field ID, already normalised. Read and written directly,
/// because building JSON objects in between was most of the garbage.
/// </summary>
public static class Stored
{
    public static readonly byte[] Empty = "{}"u8.ToArray();

    /// <summary>Values by slug: every field, null when missing. Values of removed fields are left out.</summary>
    public static Dictionary<string, object?> Read(ReadOnlySpan<byte> json, List<Field> fields)
    {
        var values = new Dictionary<string, object?>(fields.Count);
        foreach (var field in fields)
            values[field.Slug] = null;

        var reader = new Utf8JsonReader(json);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var field = FieldOf(ref reader, fields);
            reader.Read();
            if (field is null)
                reader.Skip();
            else
                values[field.Slug] = Value(ref reader, field.Type);
        }
        return values;
    }

    /// <summary>One field's value, without making anything for the others.</summary>
    public static object? ReadOne(ReadOnlySpan<byte> json, Field field)
    {
        var reader = new Utf8JsonReader(json);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var found = IdOf(ref reader) == field.Id;
            reader.Read();
            if (found)
                return Value(ref reader, field.Type);
            reader.Skip();
        }
        return null;
    }

    /// <summary><paramref name="current"/> (keeping removed fields' values) with the live fields' values replaced.</summary>
    public static string Write(ReadOnlySpan<byte> current, List<Field> fields, IReadOnlyDictionary<string, object?> values)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Max(current.Length, 64) + 64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            var reader = new Utf8JsonReader(current);
            reader.Read();
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var removed = FieldOf(ref reader, fields) is null;
                if (removed)
                    writer.WritePropertyName(reader.ValueSpan);
                reader.Read();
                var from = (int)reader.TokenStartIndex;
                reader.Skip();
                if (removed)
                    writer.WriteRawValue(current[from..(int)reader.BytesConsumed], skipInputValidation: true);
            }
            foreach (var field in fields)
            {
                if (values[field.Slug] is not { } value)
                    continue;
                writer.WritePropertyName(field.Id.ToString());
                WriteValue(writer, value);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>What changed, for the history: [{field, from, to}].</summary>
    public static string Changes(List<Field> fields, IReadOnlyDictionary<string, object?> before, IReadOnlyDictionary<string, object?> after)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var field in fields)
            {
                var (from, to) = (before.GetValueOrDefault(field.Slug), after[field.Slug]);
                if (Values.Same(from, to))
                    continue;
                writer.WriteStartObject();
                writer.WriteString("field", field.Slug);
                writer.WritePropertyName("from");
                WriteValue(writer, from);
                writer.WritePropertyName("to");
                WriteValue(writer, to);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static long IdOf(ref Utf8JsonReader reader) =>
        Utf8Parser.TryParse(reader.ValueSpan, out long id, out var used) && used == reader.ValueSpan.Length ? id : 0;

    private static Field? FieldOf(ref Utf8JsonReader reader, List<Field> fields)
    {
        var id = IdOf(ref reader);
        foreach (var field in fields)
        {
            if (field.Id == id)
                return field;
        }
        return null;
    }

    private static object? Value(ref Utf8JsonReader reader, FieldType type)
    {
        switch (type)
        {
            case var _ when reader.TokenType == JsonTokenType.Null:
                return null;
            case FieldType.Int or FieldType.Reference:
                return reader.GetInt64();
            case FieldType.Number:
                return reader.GetDecimal();
            case FieldType.Bool:
                return reader.GetBoolean();
            case FieldType.References:
                var ids = new List<long>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    ids.Add(reader.GetInt64());
                return ids;
            default:
                return reader.GetString();
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case long whole:
                writer.WriteNumberValue(whole);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case List<long> ids:
                writer.WriteStartArray();
                foreach (var id in ids)
                    writer.WriteNumberValue(id);
                writer.WriteEndArray();
                break;
            default:
                throw new InvalidOperationException($"unexpected {value.GetType()}");
        }
    }
}
