using System.Text;

namespace Couch.Library.Import;

/// <summary>
/// One node of Valve's KeyValues text format (the .vdf and .acf files Steam writes): a key
/// with either a string value or child nodes. Keys are matched without regard to case, as
/// Steam itself does.
/// </summary>
public sealed class KvNode
{
    public KvNode(string name, string? value = null)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }
    public string? Value { get; }
    public List<KvNode> Children { get; } = [];

    /// <summary>The first child with this name, or null.</summary>
    public KvNode? this[string name] => Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The value of the first child with this name, or null.</summary>
    public string? Get(string name) => this[name]?.Value;

    public long? GetLong(string name) => long.TryParse(Get(name), out long v) ? v : null;
}

public sealed record KvDocument(KvNode Root, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// A small reader for KeyValues text: quoted or bare tokens, braces for nesting, // comments,
/// the \" \\ \n \t escapes, and [$PLATFORM] conditionals (skipped). It never throws on bad
/// input: whatever was read before the problem is returned, and the problem is described in
/// <see cref="KvDocument.Error"/>.
/// </summary>
public static class KeyValues
{
    public static KvDocument Parse(string text)
    {
        var root = new KvNode("");
        var stack = new Stack<KvNode>();
        stack.Push(root);
        int i = 0;
        string? pendingKey = null;
        while (true)
        {
            string? token;
            bool quoted;
            try { token = Next(text, ref i, out quoted); }
            catch (FormatException ex) { return new(root, ex.Message); }
            if (token is null) break;
            if (!quoted && token == "{")
            {
                if (pendingKey is null) return new(root, $"an opening brace without a key at offset {i}");
                var node = new KvNode(pendingKey);
                stack.Peek().Children.Add(node);
                stack.Push(node);
                pendingKey = null;
            }
            else if (!quoted && token == "}")
            {
                if (pendingKey is not null) return new(root, $"key '{pendingKey}' has no value (offset {i})");
                if (stack.Count == 1) return new(root, $"a closing brace with nothing open at offset {i}");
                stack.Pop();
            }
            else if (!quoted && token.Length > 1 && token[0] == '[' && token[^1] == ']')
            {
                // A platform conditional such as [$WIN32] after an entry: ignored.
            }
            else if (pendingKey is null) pendingKey = token;
            else
            {
                stack.Peek().Children.Add(new KvNode(pendingKey, token));
                pendingKey = null;
            }
        }
        if (pendingKey is not null) return new(root, $"key '{pendingKey}' has no value at the end");
        if (stack.Count > 1) return new(root, "the text ended inside a block");
        return new(root, null);
    }

    private static string? Next(string s, ref int i, out bool quoted)
    {
        quoted = false;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c) || c == '﻿') { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            break;
        }
        if (i >= s.Length) return null;
        char first = s[i];
        if (first is '{' or '}') { i++; return first.ToString(); }
        var sb = new StringBuilder();
        if (first == '"')
        {
            quoted = true;
            i++;
            while (true)
            {
                if (i >= s.Length) throw new FormatException("a quoted string is not closed");
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    sb.Append(e switch { 'n' => '\n', 't' => '\t', '\\' => '\\', '"' => '"', _ => e });
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not '{' and not '}' and not '"') sb.Append(s[i++]);
        return sb.ToString();
    }
}
