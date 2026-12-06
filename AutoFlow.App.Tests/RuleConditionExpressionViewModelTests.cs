using AutoFlow.App.ViewModels;
using AutoFlow.Core.Scripting.Conditions;
using AutoFlow.Core.Scripting.Rules;
using Xunit;

namespace AutoFlow.App.Tests;

public sealed class RuleConditionExpressionViewModelTests
{
    [Fact]
    public void CompoundExpressionIsPreservedAndSummarized()
    {
        const string source = "LastCloudia.BackButton & !LastCloudia.MultiplayerRoomListLogo";
        var available = new Dictionary<string, VisualConditionSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["LastCloudia.BackButton"] = new() { Id = "LastCloudia.BackButton" },
            ["LastCloudia.MultiplayerRoomListLogo"] = new() { Id = "LastCloudia.MultiplayerRoomListLogo" }
        };
        var editor = new RuleViewModel(
            new Rule { Name = "安全返回", ConditionRef = source },
            id => available.GetValueOrDefault(id));

        Assert.Equal(source, editor.ConditionRef);
        Assert.Equal(new[] { "LastCloudia.BackButton", "LastCloudia.MultiplayerRoomListLogo" }, editor.ReferencedConditionIds);
        Assert.Contains("已解析 2 个条件", editor.ConditionSummary);
        Assert.Contains(source, editor.Summary);
        Assert.Equal(source, editor.ToModel().ConditionRef);
    }

    [Fact]
    public void InvalidExpressionStaysEditableAndShowsItsError()
    {
        var editor = new RuleViewModel(new Rule { ConditionRef = "A & !" });

        Assert.Null(editor.Condition);
        Assert.Contains("表达式无效", editor.ConditionSummary);
        Assert.Equal("A & !", editor.ToModel().ConditionRef);
    }
}
