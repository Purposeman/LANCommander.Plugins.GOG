namespace LANCommander.GOG.Inno;

/// <summary>
/// Evaluates the boolean expressions Inno Setup accepts in <c>Languages:</c>, <c>Components:</c>
/// and <c>Tasks:</c> parameters, such as <c>en de</c>, <c>not ru</c> or <c>(en or de) and not fr</c>.
/// </summary>
/// <remarks>
/// The grammar follows Inno Setup and innoextract's <c>setup::expression_match</c>: identifiers
/// separated only by whitespace or commas are alternatives, <c>and</c> binds tighter than
/// <c>or</c>, and <c>not</c> tighter still. Identifiers compare case-insensitively. An expression
/// that does not parse counts as a match, so that a condition this reader does not understand
/// keeps a file rather than dropping it.
/// </remarks>
public static class InnoExpression
{
    /// <summary>True when <paramref name="expression"/> holds, given which identifiers are true.</summary>
    /// <param name="expression">The expression. Empty means no condition, which always holds.</param>
    /// <param name="isTrue">Says whether an identifier is true.</param>
    public static bool Matches(string? expression, Func<string, bool> isTrue)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return true;

        var tokens = Tokenize(expression);
        var position = 0;

        try
        {
            var result = ParseOr(tokens, ref position, isTrue);

            return position == tokens.Count ? result : true;
        }
        catch (FormatException)
        {
            return true;
        }
    }

    /// <summary>True when <paramref name="expression"/> holds with only <paramref name="name"/> true.</summary>
    public static bool Matches(string? expression, string name)
        => Matches(expression, identifier => string.Equals(identifier, name, StringComparison.OrdinalIgnoreCase));

    private static List<string> Tokenize(string expression)
    {
        var tokens = new List<string>();
        var start = -1;

        for (var i = 0; i <= expression.Length; i++)
        {
            var c = i < expression.Length ? expression[i] : ' ';

            if (char.IsWhiteSpace(c) || c is ',' or '(' or ')')
            {
                if (start >= 0)
                {
                    tokens.Add(expression[start..i]);
                    start = -1;
                }

                if (c is '(' or ')')
                    tokens.Add(c.ToString());
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        return tokens;
    }

    private static bool Is(List<string> tokens, int position, string word)
        => position < tokens.Count && string.Equals(tokens[position], word, StringComparison.OrdinalIgnoreCase);

    // or := and (("or" | nothing) and)*
    private static bool ParseOr(List<string> tokens, ref int position, Func<string, bool> isTrue)
    {
        var result = ParseAnd(tokens, ref position, isTrue);

        while (position < tokens.Count && tokens[position] != ")")
        {
            if (Is(tokens, position, "or"))
                position++;

            // Both sides are always parsed, so a malformed tail is noticed.
            result = ParseAnd(tokens, ref position, isTrue) | result;
        }

        return result;
    }

    // and := not ("and" not)*
    private static bool ParseAnd(List<string> tokens, ref int position, Func<string, bool> isTrue)
    {
        var result = ParseNot(tokens, ref position, isTrue);

        while (Is(tokens, position, "and"))
        {
            position++;
            result = ParseNot(tokens, ref position, isTrue) & result;
        }

        return result;
    }

    // not := "not" not | "(" or ")" | identifier
    private static bool ParseNot(List<string> tokens, ref int position, Func<string, bool> isTrue)
    {
        if (position >= tokens.Count)
            throw new FormatException("The expression ends too early.");

        var token = tokens[position++];

        if (string.Equals(token, "not", StringComparison.OrdinalIgnoreCase))
            return !ParseNot(tokens, ref position, isTrue);

        if (token == "(")
        {
            var inner = ParseOr(tokens, ref position, isTrue);

            if (position >= tokens.Count || tokens[position] != ")")
                throw new FormatException("A parenthesis is not closed.");

            position++;

            return inner;
        }

        if (token == ")" || string.Equals(token, "and", StringComparison.OrdinalIgnoreCase) || string.Equals(token, "or", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Unexpected '{token}'.");

        return isTrue(token);
    }
}
