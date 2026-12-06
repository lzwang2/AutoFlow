namespace AutoFlow.Core.Scripting.Rules;

/// <summary>Thrown when a rule condition expression cannot be parsed.</summary>
public sealed class ConditionExpressionParseException : FormatException
{
    public ConditionExpressionParseException(string message, int position)
        : base($"{message}（位置 {position}）")
    {
        Position = position;
    }

    public int Position { get; }
}

/// <summary>
/// Parsed boolean expression used by a rule's ConditionRef. The expression keeps the original
/// reference string in the Rule model while exposing the unique condition IDs for resolution.
/// </summary>
public sealed class ConditionExpression
{
    private readonly Node _root;

    internal ConditionExpression(Node root, IReadOnlyList<string> conditionIds)
    {
        _root = root;
        ConditionIds = conditionIds;
    }

    public IReadOnlyList<string> ConditionIds { get; }

    public bool Evaluate(Func<string, bool> conditionValue)
    {
        ArgumentNullException.ThrowIfNull(conditionValue);
        return _root.Evaluate(conditionValue);
    }

    internal abstract class Node
    {
        public abstract bool Evaluate(Func<string, bool> conditionValue);
    }

    internal sealed class ReferenceNode(string id) : Node
    {
        public override bool Evaluate(Func<string, bool> conditionValue) => conditionValue(id);
    }

    internal sealed class NotNode(Node operand) : Node
    {
        public override bool Evaluate(Func<string, bool> conditionValue) => !operand.Evaluate(conditionValue);
    }

    internal sealed class AndNode(Node left, Node right) : Node
    {
        public override bool Evaluate(Func<string, bool> conditionValue) => left.Evaluate(conditionValue) && right.Evaluate(conditionValue);
    }

    internal sealed class OrNode(Node left, Node right) : Node
    {
        public override bool Evaluate(Func<string, bool> conditionValue) => left.Evaluate(conditionValue) || right.Evaluate(conditionValue);
    }
}

/// <summary>Small recursive-descent parser for rule ConditionRef expressions.</summary>
public static class ConditionExpressionParser
{
    public static ConditionExpression? Parse(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;
        var parser = new Parser(expression);
        var root = parser.ParseExpression();
        parser.SkipWhitespace();
        if (!parser.End)
            throw parser.Error($"表达式末尾有多余符号 '{parser.Current}'");

        return new ConditionExpression(root, parser.ConditionIds.ToArray());
    }

    private sealed class Parser(string text)
    {
        private int _position;
        private readonly HashSet<string> _seenIds = new(StringComparer.OrdinalIgnoreCase);

        public string Text { get; } = text;
        public List<string> ConditionIds { get; } = new();
        public bool End => _position >= Text.Length;
        public char Current => End ? '\0' : Text[_position];

        public ConditionExpression.Node ParseExpression() => ParseOr();

        private ConditionExpression.Node ParseOr()
        {
            var left = ParseAnd();
            while (Take('|')) left = new ConditionExpression.OrNode(left, ParseAnd());
            return left;
        }

        private ConditionExpression.Node ParseAnd()
        {
            var left = ParseUnary();
            while (Take('&')) left = new ConditionExpression.AndNode(left, ParseUnary());
            return left;
        }

        private ConditionExpression.Node ParseUnary()
        {
            SkipWhitespace();
            if (Take('!')) return new ConditionExpression.NotNode(ParseUnary());
            if (Take('('))
            {
                var nested = ParseExpression();
                SkipWhitespace();
                if (!Take(')')) throw Error("缺少右括号 ')' ");
                return nested;
            }

            var id = ReadConditionId();
            if (id.Length == 0)
                throw Error(End ? "表达式缺少条件 ID" : $"此处需要条件 ID，发现 '{Current}'");
            if (_seenIds.Add(id)) ConditionIds.Add(id);
            return new ConditionExpression.ReferenceNode(id);
        }

        private string ReadConditionId()
        {
            SkipWhitespace();
            var start = _position;
            while (!End && !char.IsWhiteSpace(Current) && Current is not ('!' or '&' or '|' or '(' or ')'))
                _position++;
            return Text[start.._position];
        }

        public bool Take(char expected)
        {
            SkipWhitespace();
            if (Current != expected) return false;
            _position++;
            return true;
        }

        public void SkipWhitespace()
        {
            while (!End && char.IsWhiteSpace(Current)) _position++;
        }

        public ConditionExpressionParseException Error(string message) => new(message, _position);
    }
}
