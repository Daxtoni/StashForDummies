using System;
using System.Collections.Generic;
using System.Linq;
using ItemFilterLibrary;

namespace StashForDummies;

/// <summary>Compiles "Item Query" filters (item filter syntax, like .ifl files) and remembers the result per text.</summary>
public static class ItemQueries
{
    private const int MaxCached = 200;

    /// <param name="Error">Null when the query can be used.</param>
    public sealed record Compiled(ItemFilter Filter, string Error);

    private static readonly Dictionary<string, Compiled> Cache = [];

    public static Compiled Get(string text)
    {
        text ??= "";
        if (Cache.TryGetValue(text, out var compiled))
            return compiled;

        if (Cache.Count >= MaxCached)
            Cache.Clear();
        return Cache[text] = Compile(text);
    }

    private static Compiled Compile(string text)
    {
        try
        {
            var filter = ItemFilter.LoadFromString(text);
            if (filter.Queries.Count == 0)
                return new Compiled(null, "the query is empty");

            // One bad query spoils the whole filter: half of it could sort items in a way nobody asked for.
            var broken = filter.Queries.Select(x => x.Item1).FirstOrDefault(x => x.FailedToCompile);
            return broken == null
                ? new Compiled(filter, null)
                : new Compiled(null, $"line {broken.InitialLine}: {FirstLine(broken.Error)}");
        }
        catch (Exception e)
        {
            return new Compiled(null, FirstLine(e.Message));
        }
    }

    private static string FirstLine(string text) =>
        (text ?? "").Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x != "") ?? "does not compile";
}
