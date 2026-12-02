using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using KoikatsuSceneGallery.Models;

namespace KoikatsuSceneGallery.Helpers;

public enum OptionListAddStatus
{
    Added,
    Invalid,
    Duplicate,
}

/// <summary>
/// Manages an observable set of parsed option strings or values for settings pages
/// without duplicating validation, deduplication, persistence, and change callbacks.
/// </summary>
public sealed class ObservableOptionList<T>(
    Func<string?, (bool Valid, T Value)> parser,
    IEqualityComparer<T>? comparer = null)
{
    private readonly IEqualityComparer<T> _comparer = comparer ?? EqualityComparer<T>.Default;

    public ObservableCollection<T> Items { get; } = [];

    public bool Contains(T value) => Items.Contains(value, _comparer);

    public OptionListAddStatus TryAdd(string? rawInput, [MaybeNullWhen(false)] out T added)
    {
        var (valid, value) = parser(rawInput);
        if (!valid)
        {
            added = default!;
            return OptionListAddStatus.Invalid;
        }

        if (Contains(value))
        {
            added = default!;
            return OptionListAddStatus.Duplicate;
        }

        Items.Add(value);
        added = value;
        return OptionListAddStatus.Added;
    }

    public async Task<OptionListAddStatus> AddAsync(
        string? rawInput,
        Func<Task> saveAsync,
        Action? onChanged = null)
    {
        var status = TryAdd(rawInput, out _);
        if (status != OptionListAddStatus.Added)
            return status;

        await saveAsync();
        onChanged?.Invoke();
        return OptionListAddStatus.Added;
    }

    public bool TryRemove(T value)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (_comparer.Equals(Items[i], value))
            {
                Items.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    public async Task<bool> RemoveAsync(
        T value,
        Func<Task> saveAsync,
        Action? onChanged = null)
    {
        if (!TryRemove(value))
            return false;

        await saveAsync();
        onChanged?.Invoke();
        return true;
    }

    public void ReplaceAll(IEnumerable<T>? values)
    {
        Items.Clear();
        if (values is null)
            return;

        foreach (var value in values)
            Items.Add(value);
    }

    public HashSet<T> ToHashSet() => new(Items, _comparer);

    public List<T> ToList() => [.. Items];
}

public static class ResolutionOptionList
{
    public static (bool Valid, string Value) ParsePositive(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return (false, string.Empty);

        var normalized = rawInput.Trim().Replace('X', 'x').Replace('×', 'x');
        var parsed = ResolutionOption.TryParse(normalized);
        if (parsed is null || parsed.Width <= 0 || parsed.Height <= 0)
            return (false, string.Empty);

        return (true, parsed.ToString());
    }

    public static ObservableOptionList<string> Create()
        => new(ParsePositive, StringComparer.Ordinal);
}
