using AutoFlow.Core.Scripting;
using AutoFlow.Core.Scripting.Actions;
using AutoFlow.Core.Scripting.Conditions;
using AutoFlow.Core.Scripting.Handlers;
using AutoFlow.Core.Scripting.Instructions;
using Newtonsoft.Json;
using Xunit;

namespace AutoFlow.Core.Tests;

public sealed class ActionBlockCompositionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AutoFlowCompose_" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    private static ActionSpec Click(int x) => new() { Type = CommandType.Click, Parameters = new() { ["PositionX"] = x, ["IntervalToNextInstructionMs"] = 0 } };
    private static ActionBlock Block(string id, params ScriptStep[] steps) => new() { Id = id, ComposedSteps = steps.ToList() };

    [Fact]
    public void NestedAndRepeatedBlocksExpandInOrderAndRoundTripReferences()
    {
        var library = new ActionBlockLibrary(_root);
        library.Save(new ActionBlock { Id = "Home", Steps = [Click(42)] }, "Game");
        library.Save(Block("Middle", ScriptStep.FromBlock("Home")), "Game");
        var parent = Block("Parent", ScriptStep.FromAction(Click(1)), ScriptStep.FromBlock("Middle"), ScriptStep.FromBlock("Home"));
        library.Save(parent, "Game");
        var reloaded = new ActionBlockLibrary(_root); Assert.Empty(reloaded.LoadGame("Game"));
        Assert.Equal("Middle", reloaded.Require("Parent", "test").ComposedSteps[1].BlockRef!.BlockId);
        var output = new ScriptStepExpander(null, reloaded).Expand([ScriptStep.FromBlock("Parent")], "test", "test");
        Assert.Equal(new double[] { 1, 42, 42 }, output.Select(a => a.Instruction.PositionX));
        Assert.Contains("Middle", output[1].Origin);
        Assert.Equal(new double[] { 1, 42, 42 }, reloaded.Expand([new ActionBlockRef { BlockId = "Parent" }], "old-api").Select(a => a.PositionX));
    }

    [Fact]
    public void MissingCyclesConflictingListsAndUnconfiguredChildrenFail()
    {
        var a = Block("A", ScriptStep.FromBlock("B")); var b = Block("B", ScriptStep.FromBlock("A"));
        var map = new Dictionary<string, ActionBlock> { ["A"] = a, ["B"] = b };
        var error = Assert.Throws<ActionBlockResolutionException>(() => ActionBlockGraph.Expand([ScriptStep.FromBlock("A")], id => map[id], "test"));
        Assert.Contains("A → B → A", error.Message);
        a.ComposedSteps = [ScriptStep.FromBlock("A")];
        Assert.Throws<ActionBlockResolutionException>(() => ActionBlockGraph.Expand([ScriptStep.FromBlock("A")], id => map[id], "test"));
        a.Steps = [Click(1)]; Assert.Throws<ActionBlockResolutionException>(() => a.EffectiveSteps());
        a.Steps = []; a.ComposedSteps = [ScriptStep.FromAction(Click(1))]; a.IsConfigured = false;
        Assert.Throws<InvalidOperationException>(() => ActionBlockGraph.Expand([ScriptStep.FromBlock("A")], id => map[id], "test"));
        Assert.Single(ActionBlockGraph.Expand([ScriptStep.FromBlock("A")], id => map[id], "save", false));
        var library = new ActionBlockLibrary(_root);
        Assert.Throws<ActionBlockResolutionException>(() => library.Save(Block("Missing", ScriptStep.FromBlock("Unknown")), "Game"));
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public void DepthAndExpandedCountAreBoundedAndDiamondReferencesRemainLegal()
    {
        var map = new Dictionary<string, ActionBlock>();
        for (var i = 1; i <= 33; i++) map[i.ToString()] = i == 33 ? new ActionBlock { Id = "33", Steps = [Click(1)] }
            : Block(i.ToString(), ScriptStep.FromBlock((i+1).ToString()));
        Assert.Throws<ActionBlockResolutionException>(() => ActionBlockGraph.Expand([ScriptStep.FromBlock("1")], id => map[id], "depth"));
        map["32"] = new ActionBlock { Id = "32", Steps = [Click(1)] };
        Assert.Single(ActionBlockGraph.Expand([ScriptStep.FromBlock("1")], id => map[id], "depth"));
        var actions = Enumerable.Range(0, 10001).Select(i => ScriptStep.FromAction(Click(i))).ToArray();
        Assert.Throws<ActionBlockResolutionException>(() => ActionBlockGraph.Expand(actions, id => map[id], "count"));
        Assert.Equal(10000, ActionBlockGraph.Expand(actions.Take(10000).ToArray(), id => map[id], "count").Count);
    }

    [Fact]
    public void BrowsingIncompleteGraphsIsBoundedAndRetainsOtherResources()
    {
        var a = Block("A", ScriptStep.FromBlock("A"), ScriptStep.FromBlock("Missing"), ScriptStep.FromAction(Click(1)));
        a.IsConfigured = false;
        var graph = ActionBlockGraph.Discover(["A"], id => id == "A" ? a : throw new ActionBlockResolutionException(id));
        Assert.Equal(new[] { "A", "Missing" }, graph.Blocks);
        Assert.Equal(2, graph.Errors.Count);
    }

    [Fact]
    public void SnapshotIncludesNestedBlocksAndSkillRestrictionsApplyAfterExpansion()
    {
        var library = new ActionBlockLibrary(_root);
        library.Save(new ActionBlock { Id = "Child", Steps = [Click(42)] }, "Game");
        library.Save(Block("Parent", ScriptStep.FromBlock("Child")), "Game");
        var snapshot = new SharedScriptResources(null, library, InstructionHandlerRegistry.CreateDefault());
        library.Require("Child", "test").Steps[0] = Click(80);
        Assert.Equal(42, Assert.Single(snapshot.ResolveBlock("Parent", "test")).Instruction.PositionX);
        Assert.Equal(80, Assert.Single(new SharedScriptResources(null, library, InstructionHandlerRegistry.CreateDefault()).ResolveBlock("Parent", "test")).Instruction.PositionX);
    }

    [Fact]
    public void DailyParentsShareTheSameReturnHomeDefinitionAndTiming()
    {
        var library = new ActionBlockLibrary(Path.Combine(AppContext.BaseDirectory, "RuleTemplates")); library.LoadGame("LastCloudia");
        var p = "LastCloudia.DailyCollection.";
        foreach (var id in new[] { "CollectAndSendFriends", "ConfirmGiftsAndHome" })
        {
            var block = library.Require(p + id, "test");
            Assert.Empty(block.Steps); Assert.Equal(p + "ReturnHome", block.ComposedSteps.Last().BlockRef!.BlockId);
            var output = ActionBlockGraph.Expand([ScriptStep.FromBlock(block.Id)], x => library.Require(x, "test"), "test", false);
            Assert.Equal(0, ActionSpecMapper.ToInstruction(output.Last().Action).IntervalToNextInstructionMs);
            var expectedDelays = id == "CollectAndSendFriends" ? new[] { 1000, 5000, 1000, 1000, 0 } : new[] { 1000, 0 };
            Assert.Equal(expectedDelays, output.Select(a => ActionSpecMapper.ToInstruction(a.Action).IntervalToNextInstructionMs));
        }
        var home = library.Require(p + "ReturnHome", "test"); home.Steps[0].Parameters["PositionX"] = 375;
        foreach (var id in new[] { "CollectAndSendFriends", "ConfirmGiftsAndHome", "ReturnHome" })
        {
            var output = ActionBlockGraph.Expand([ScriptStep.FromBlock(p + id)], x => library.Require(x, "test"), "test", false);
            Assert.Equal(375, ActionSpecMapper.ToInstruction(output.Last().Action).PositionX);
        }
    }
    private sealed class RestrictedSkill(string id) : AutoFlow.Core.Skills.ISkill
    {
        public string Name => id;
        public string Description => "composition test";
        public IReadOnlyList<AutoFlow.Core.Skills.SkillActionReference> SharedActions => [new("Parent")];
        public Task ExecuteAsync(ScriptExecutionContext context, Dictionary<string, object>? parameters, CancellationToken ct) => Task.CompletedTask;
    }
    private sealed class RecordingHandler(Action<Instruction> record) : IInstructionHandler
    {
        public CommandType CommandType => CommandType.Click;
        public Task ExecuteAsync(Instruction instruction, ScriptExecutionContext context, CancellationToken ct)
        { record(instruction); return Task.CompletedTask; }
    }
    private static ScriptExecutionContext Context() => new()
    { Capture = null!, Input = null!, CoordinateTransform = null!, WindowInfo = null!, TemplateMatch = null! };

    [Fact]
    public async Task NestedExecutionPreservesOrderAndCancellationStopsBeforeNextChild()
    {
        var blocks = new ActionBlockLibrary(_root);
        blocks.Save(new ActionBlock { Id = "Child", Steps = [Click(2), Click(3)] }, "Game");
        blocks.Save(Block("Parent", ScriptStep.FromAction(Click(1)), ScriptStep.FromBlock("Child"), ScriptStep.FromAction(Click(4))), "Game");
        using var cts = new CancellationTokenSource();
        var actual = new List<double>();
        var registry = new InstructionHandlerRegistry();
        registry.Register(new RecordingHandler(i => { actual.Add(i.PositionX); if (i.PositionX == 2) cts.Cancel(); }));
        var snapshot = new SharedScriptResources(null, blocks, registry);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => snapshot.ExecuteBlockAsync("Parent", "test", Context(), cts.Token));
        Assert.Equal(new double[] { 1, 2 }, actual);
    }

    [Fact]
    public void SkillRestrictionsAndReadinessIncludeNestedChildrenBeforeExecution()
    {
        var blocks = new ActionBlockLibrary(_root);
        blocks.Save(new ActionBlock { Id = "Child", Steps = [new ActionSpec { Type = CommandType.CallSkill }] }, "Game");
        blocks.Save(Block("Parent", ScriptStep.FromBlock("Child")), "Game");
        var skill = new RestrictedSkill("CompositionTest." + Guid.NewGuid().ToString("N"));
        AutoFlow.Core.Skills.SkillRegistry.Instance.Register(skill);
        var steps = new[] { new ExpandedStep { Instruction = new Instruction { CommandType = CommandType.CallSkill, SkillName = skill.Name }, Origin = "test" } };
        var error = Assert.Throws<InvalidOperationException>(() => new SharedScriptResources(null, blocks, InstructionHandlerRegistry.CreateDefault()).ValidateSkillDependencies(steps));
        Assert.Contains("点击／等待", error.Message);
        blocks.Require("Child", "test").Steps = [Click(2)];
        blocks.Require("Child", "test").IsConfigured = false;
        error = Assert.Throws<InvalidOperationException>(() => new SharedScriptResources(null, blocks, InstructionHandlerRegistry.CreateDefault()).ValidateSkillDependencies(steps));
        Assert.Contains("Child", error.Message); Assert.Contains("Parent", error.Message);
    }

    [Fact]
    public void SaveAllowsIncompleteAndEmptyChildrenButRejectsCyclesWithoutWriting()
    {
        var library = new ActionBlockLibrary(_root);
        library.Save(new ActionBlock { Id = "Draft", IsConfigured = false }, "Game");
        var parent = Block("Parent", ScriptStep.FromBlock("Draft")); parent.IsConfigured = false;
        var path = library.Save(parent, "Game");
        var original = File.ReadAllText(path);
        parent.ComposedSteps.Add(ScriptStep.FromBlock("Parent"));
        Assert.Throws<ActionBlockResolutionException>(() => library.Save(parent, "Game"));
        Assert.Equal(original, File.ReadAllText(path));
        parent.ComposedSteps.RemoveAt(1);
        var graph = ActionBlockGraph.Discover(["Parent"], id => library.Require(id, "test"));
        Assert.Empty(graph.Errors); Assert.Equal(new[] { "Parent", "Draft" }, graph.Blocks);
    }

    [Fact]
    public void NestedConditionDependenciesAreReadFromActualStepsNotStaleCache()
    {
        var atom = new ActionSpec { Type = CommandType.WaitImage, Parameters = new() { ["ConditionRef"] = "Actual.Condition" } };
        var child = new ActionBlock { Id = "Child", Steps = [atom], ConditionRefs = ["Stale.Condition"] };
        var parent = Block("Parent", ScriptStep.FromBlock("Child"));
        var graph = ActionBlockGraph.Discover(["Parent"], id => id == "Parent" ? parent : child);
        Assert.Equal(new[] { "Actual.Condition" }, graph.Conditions);
    }}
