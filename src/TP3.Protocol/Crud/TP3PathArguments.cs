using System.Globalization;
using System.Text;

namespace TP3.Protocol.Crud;

public static class TP3PathArguments
{
    public static string Escape(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var result = new StringBuilder("\"");
        foreach (var character in path)
        {
            switch (character)
            {
                case '"': result.Append("\\\""); break;
                case '\\': result.Append("\\\\"); break;
                case '\n': result.Append("\\n"); break;
                case '\r': result.Append("\\r"); break;
                case '\t': result.Append("\\t"); break;
                default:
                    if (char.IsControl(character) || character is '\u2028' or '\u2029')
                        result.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        result.Append(character);
                    break;
            }
        }
        return result.Append('"').ToString();
    }

    public static string[] Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var result = new List<string>();
        var i = 0;
        while (i < input.Length)
        {
            if (char.IsWhiteSpace(input[i]))
            {
                i++;
                continue;
            }

            if (input[i] != '"')
            {
                var start = i;
                while (i < input.Length && !char.IsWhiteSpace(input[i])) i++;
                result.Add(input[start..i]);
                continue;
            }

            i++;
            var value = new StringBuilder();
            var closed = false;
            while (i < input.Length)
            {
                var character = input[i++];
                if (character == '"')
                {
                    closed = true;
                    break;
                }
                if (character == '\\')
                {
                    if (i >= input.Length)
                        throw new ArgumentException("Incomplete path escape.", nameof(input));
                    character = input[i++];
                    switch (character)
                    {
                        case '"': case '\\': case '/': value.Append(character); break;
                        case 'n': value.Append('\n'); break;
                        case 'r': value.Append('\r'); break;
                        case 't': value.Append('\t'); break;
                        case 'b': value.Append('\b'); break;
                        case 'f': value.Append('\f'); break;
                        case 'u':
                            if (i + 4 > input.Length ||
                                !ushort.TryParse(input.AsSpan(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                                throw new ArgumentException("Invalid Unicode path escape.", nameof(input));
                            value.Append((char)code);
                            i += 4;
                            break;
                        default: throw new ArgumentException("Invalid path escape.", nameof(input));
                    }
                }
                else
                {
                    if (char.IsControl(character))
                        throw new ArgumentException("Control characters in quoted paths must be escaped.", nameof(input));
                    value.Append(character);
                }
            }
            if (!closed)
                throw new ArgumentException("Unterminated quoted path.", nameof(input));
            if (i < input.Length && !char.IsWhiteSpace(input[i]))
                throw new ArgumentException("Quoted paths must be separated by whitespace.", nameof(input));
            result.Add(value.ToString());
        }
        return result.ToArray();
    }
}
