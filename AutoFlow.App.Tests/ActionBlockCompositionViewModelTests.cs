using AutoFlow.App.ViewModels;
using AutoFlow.Core.Scripting;
using AutoFlow.Core.Scripting.Actions;
using AutoFlow.Core.Scripting.Instructions;
using Newtonsoft.Json;
using Xunit;

namespace AutoFlow.App.Tests;

public sealed class ActionBlockCompositionViewModelTests
{
    [Fact]
    public void EditorConvertsAtomsToCompositionAndKeepsReferencesWhenReopened()
    {
        var model = new ActionBlock { Id = "Parent", Steps = [new ActionSpec { Type = CommandType.Click }] };
        var child = new ActionBlock { Id = "Child", Name = "返回主页", Steps = [new ActionSpec { Type = CommandType.Click }] };
        var editor = new ActionBlockViewModel(model, null, id => id == child.Id ? child : null);
        editor.Steps.Add(StepViewModel.ForBlock("Child", "共用主页", null, id => child));
        editor.ApplyToModel();
        Assert.Empty(model.Steps); Assert.Equal(2, model.ComposedSteps.Count);
        var saved = JsonConvert.DeserializeObject<ActionBlock>(JsonConvert.SerializeObject(model))!;
        var reopened = new ActionBlockViewModel(saved, null, id => child);
        Assert.Equal("Child", reopened.Steps[1].BlockId);
        Assert.Contains("共用主页", reopened.Steps[1].Summary);
        Assert.Contains("Child", reopened.Steps[1].Summary);
        Assert.Null(reopened.Steps[1].Action);
        reopened.Steps.Move(1, 0); reopened.ApplyToModel();
        Assert.Equal("Child", reopened.Model.ComposedSteps[0].BlockRef!.BlockId);
        reopened.Steps.RemoveAt(0); reopened.ApplyToModel();
        Assert.Empty(reopened.Model.Steps); Assert.Single(reopened.Model.ComposedSteps);
    }

    [Fact]
    public void DirectConditionCacheExcludesChildReferencesAndPreservesUnconfiguredDrafts()
    {
        var model = new ActionBlock { Id = "Draft", IsConfigured = false };
        var editor = new ActionBlockViewModel(model);
        editor.Steps.Add(StepViewModel.ForAction(new Instruction { CommandType = CommandType.WaitImage }, conditionRef: "Direct.Condition"));
        editor.Steps.Add(StepViewModel.ForBlock("Child"));
        editor.ApplyToModel();
        Assert.Equal(new[] { "Direct.Condition" }, model.ConditionRefs);
        Assert.False(model.IsConfigured);
    }
}
