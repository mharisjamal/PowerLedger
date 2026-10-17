using System.Collections;

namespace PowerLedger.App;

/// <summary>
/// A read-only list that equals any other holding the same items in the same order (Plan AG), so a record that holds one,
/// as <see cref="UiPreferences"/> holds the apps not to be told of, keeps the value equality the rest of it has.
/// </summary>
internal sealed class EqualList<T> : IReadOnlyList<T>, IEquatable<EqualList<T>>
{
    private readonly T[] _items;

    private EqualList(T[] items) => _items = items;

    public static EqualList<T> Empty { get; } = new([]);

    /// <summary>The items as an equal list: this one when it is one, the empty one for none or null.</summary>
    public static EqualList<T> Of(IEnumerable<T>? items) => items switch
    {
        null => Empty,
        EqualList<T> list => list,
        _ => items.ToArray() is { Length: > 0 } array ? new EqualList<T>(array) : Empty,
    };

    public T this[int index] => _items[index];

    public int Count => _items.Length;

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(EqualList<T>? other) => other is not null && _items.SequenceEqual(other._items);

    public override bool Equals(object? obj) => obj is EqualList<T> other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in _items) hash.Add(item);
        return hash.ToHashCode();
    }

    public override string ToString() => "[" + string.Join(", ", _items) + "]";
}
