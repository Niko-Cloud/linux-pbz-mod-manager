using System.Text;

namespace UEManager.Core.Stores;

/// <summary>
/// Valve's KeyValues text format, as used by Steam's .vdf and .acf files:
/// quoted (or bare) keys, each followed by a string value or a { } block.
/// A node is either a value or a list of children; keys may repeat.
/// </summary>
internal sealed class VdfNode
{
    private readonly List<KeyValuePair<string, VdfNode>> children = [];

    private VdfNode(string? value)
    {
        Value = value;
    }

    /// <summary>The string value, or null for a block.</summary>
    public string? Value { get; }

    public IReadOnlyList<KeyValuePair<string, VdfNode>> Children => children;

    /// <summary>The first child with this key, compared without case.</summary>
    public VdfNode? Child(string key) =>
        children.FirstOrDefault(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    public string? Text(string key) => Child(key)?.Value;

    /// <summary>A new empty block, to build a file with.</summary>
    public static VdfNode NewBlock() => new(null);

    /// <summary>Sets the string value of the first child with this key, or adds one.</summary>
    public void SetText(string key, string value)
    {
        var index = children.FindIndex(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            children[index] = new KeyValuePair<string, VdfNode>(children[index].Key, new VdfNode(value));
        else
            children.Add(new KeyValuePair<string, VdfNode>(key, new VdfNode(value)));
    }

    /// <summary>The first block with this key, added when there is none.</summary>
    /// <exception cref="FormatException">The key holds a string, not a block.</exception>
    public VdfNode Block(string key)
    {
        var existing = Child(key);
        if (existing is not null)
            return existing.Value is null ? existing : throw new FormatException($"\"{key}\" is a value, not a block.");
        var block = new VdfNode(null);
        children.Add(new KeyValuePair<string, VdfNode>(key, block));
        return block;
    }

    /// <summary>The node as text, the way Steam writes its files: tabs, quoted keys and values.</summary>
    public string Write()
    {
        var builder = new StringBuilder();
        WriteChildren(builder, this, 0);
        return builder.ToString();
    }

    private static void WriteChildren(StringBuilder builder, VdfNode node, int depth)
    {
        foreach (var (key, child) in node.children)
        {
            builder.Append('\t', depth).Append('"').Append(Escape(key)).Append('"');
            if (child.Value is not null)
            {
                builder.Append("\t\t\"").Append(Escape(child.Value)).Append("\"\n");
                continue;
            }
            builder.Append('\n').Append('\t', depth).Append("{\n");
            WriteChildren(builder, child, depth + 1);
            builder.Append('\t', depth).Append("}\n");
        }
    }

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\t", "\\t");

    /// <summary>Whether two nodes hold the same keys and values in the same order.</summary>
    public bool SameAs(VdfNode other) =>
        Value == other.Value && children.Count == other.children.Count
        && children.Zip(other.children).All(pair => pair.First.Key == pair.Second.Key && pair.First.Value.SameAs(pair.Second.Value));

    /// <exception cref="FormatException">The text is not well-formed KeyValues.</exception>
    public static VdfNode Parse(string text)
    {
        var root = new VdfNode(null);
        ReadChildren(new Tokenizer(text), root, isRoot: true);
        return root;
    }

    private static void ReadChildren(Tokenizer tokens, VdfNode parent, bool isRoot)
    {
        while (tokens.Next() is { } key)
        {
            if (key.Kind == TokenKind.Close)
            {
                if (isRoot)
                    throw new FormatException("Unexpected '}'.");
                return;
            }
            if (key.Kind == TokenKind.Open)
                throw new FormatException("A '{' has no key in front of it.");

            var value = tokens.Next() ?? throw new FormatException($"Key \"{key.Text}\" has no value.");
            VdfNode child;
            if (value.Kind == TokenKind.Open)
            {
                child = new VdfNode(null);
                ReadChildren(tokens, child, isRoot: false);
            }
            else if (value.Kind == TokenKind.String)
            {
                child = new VdfNode(value.Text);
            }
            else
            {
                throw new FormatException($"Key \"{key.Text}\" has no value.");
            }
            parent.children.Add(new KeyValuePair<string, VdfNode>(key.Text, child));
        }
        if (!isRoot)
            throw new FormatException("A '{' is never closed.");
    }

    private enum TokenKind
    {
        String,
        Open,
        Close,
    }

    private readonly record struct Token(TokenKind Kind, string Text);

    private sealed class Tokenizer(string text)
    {
        private int position;

        public Token? Next()
        {
            SkipSpaceAndComments();
            if (position >= text.Length)
                return null;
            switch (text[position])
            {
                case '{':
                    position++;
                    return new Token(TokenKind.Open, "{");
                case '}':
                    position++;
                    return new Token(TokenKind.Close, "}");
                case '"':
                    return Quoted();
                default:
                    return Bare();
            }
        }

        private void SkipSpaceAndComments()
        {
            while (position < text.Length)
            {
                if (char.IsWhiteSpace(text[position]))
                {
                    position++;
                }
                else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '/')
                {
                    while (position < text.Length && text[position] != '\n')
                        position++;
                }
                else
                {
                    return;
                }
            }
        }

        /// <summary>A quoted string. Steam escapes backslashes in paths, as in "D:\\SteamLibrary".</summary>
        private Token Quoted()
        {
            var builder = new StringBuilder();
            position++;
            while (position < text.Length)
            {
                var c = text[position++];
                if (c == '"')
                    return new Token(TokenKind.String, builder.ToString());
                if (c == '\\' && position < text.Length)
                {
                    var escaped = text[position++];
                    builder.Append(escaped switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        _ => escaped,
                    });
                }
                else
                {
                    builder.Append(c);
                }
            }
            throw new FormatException("A quoted string is never closed.");
        }

        private Token Bare()
        {
            var start = position;
            while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}' or '"'))
                position++;
            return new Token(TokenKind.String, text[start..position]);
        }
    }
}
