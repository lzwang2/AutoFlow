using AutoFlow.Core.Scripting.Rules;
using Xunit;

namespace AutoFlow.Core.Tests;

public sealed class ConditionExpressionTests
{
    [Fact]
    public void EmptyReferenceIsTheUnconditionalSentinel()
    {
        Assert.Null(ConditionExpressionParser.Parse(null));
        Assert.Null(ConditionExpressionParser.Parse("   "));
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("A & B", "A,B")]
    [InlineData("A & !B", "A,B")]
    [InlineData("(A | B) & !C", "A,B,C")]
    [InlineData("A | A | B", "A,B")]
    public void ParsesReferencesAndKeepsUniqueIds(string source, string ids)
    {
        var expression = ConditionExpressionParser.Parse(source)!;
        Assert.Equal(ids.Split(','), expression.ConditionIds);
    }

    [Fact]
    public void OperatorsUseNotThenAndThenOrPrecedence()
    {
        var expression = ConditionExpressionParser.Parse("A | B & !C")!;

        Assert.True(expression.Evaluate(id => id switch
        {
            "A" => false,
            "B" => true,
            "C" => false,
            _ => false
        }));
        Assert.False(expression.Evaluate(id => id == "C"));
    }

    [Theory]
    [InlineData("!A", false, false, false, true)]
    [InlineData("A & B", true, true, false, true)]
    [InlineData("A & B", true, false, false, false)]
    [InlineData("A | B", false, true, false, true)]
    [InlineData("(A | B) & !C", true, false, true, false)]
    public void EvaluatesBooleanForms(string source, bool a, bool b, bool c, bool expected)
    {
        var expression = ConditionExpressionParser.Parse(source)!;
        var result = expression.Evaluate(id => id switch { "A" => a, "B" => b, "C" => c, _ => false });
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("A &")]
    [InlineData("A | (B")]
    [InlineData("! & A")]
    [InlineData("A B")]
    public void InvalidExpressionsReportParsePosition(string source)
    {
        var error = Assert.Throws<ConditionExpressionParseException>(() => ConditionExpressionParser.Parse(source));
        Assert.True(error.Position >= 0);
    }
}
