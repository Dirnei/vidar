namespace Vidar.Host.History;

/// <summary>
/// Comparison of stored values (see <see cref="Persistence.StoredValue"/>): a bool, a string, a
/// number of any width, an object of fields, a list, or null. Numbers compare by value whatever
/// their type, objects field by field in any order, lists item by item.
/// </summary>
public static class StoredValues
{
    public static bool AreEqual(object? a, object? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (TryNumber(a, out var x) && TryNumber(b, out var y)) return x.Equals(y);
        if (a is string || b is string) return a.Equals(b);

        if (a is IEnumerable<KeyValuePair<string, object>> fieldsA)
        {
            if (b is not IEnumerable<KeyValuePair<string, object>> fieldsB) return false;
            var other = new Dictionary<string, object?>();
            foreach (var (key, value) in fieldsB) other[key] = value;
            var count = 0;
            foreach (var (key, value) in fieldsA)
            {
                count++;
                if (!other.TryGetValue(key, out var otherValue) || !AreEqual(value, otherValue)) return false;
            }
            return count == other.Count;
        }

        if (a is System.Collections.IEnumerable itemsA)
        {
            if (b is not System.Collections.IEnumerable itemsB || b is IEnumerable<KeyValuePair<string, object>>) return false;
            var left = itemsA.Cast<object?>().ToList();
            var right = itemsB.Cast<object?>().ToList();
            if (left.Count != right.Count) return false;
            for (var i = 0; i < left.Count; i++)
                if (!AreEqual(left[i], right[i])) return false;
            return true;
        }

        return a.Equals(b);
    }

    public static bool TryNumber(object? value, out double number)
    {
        switch (value)
        {
            case double d: number = d; return true;
            case float f: number = f; return true;
            case int i: number = i; return true;
            case long l: number = l; return true;
            case short s: number = s; return true;
            case byte b: number = b; return true;
            case decimal m: number = (double)m; return true;
            default: number = 0; return false;
        }
    }
}
