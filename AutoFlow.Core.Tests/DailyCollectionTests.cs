using AutoFlow.Core.Scripting;
using AutoFlow.Core.Scripting.Actions;
using AutoFlow.Core.Scripting.Conditions;
using AutoFlow.Core.Scripting.Handlers;
using AutoFlow.Core.Scripting.Instructions;
using AutoFlow.Core.Skills.LastCloudia.DailyCollection;
using Newtonsoft.Json;
using OpenCvSharp;
using Xunit;

namespace AutoFlow.Core.Tests;

public sealed class DailyCollectionTests
{
    private const string P = DailyCollectionSkill.Prefix;
    private static ScriptExecutionContext Context(List<string>? logs = null) => new()
    {
        Capture = null!, Input = null!, CoordinateTransform = null!, WindowInfo = null!, TemplateMatch = null!,
        Logger = logs is null ? null : logs.Add
    };
    private sealed class Runtime : IDailyCollectionRuntime
    {
        public Queue<string[]> Frames { get; } = new();
        private string[] _current = [];
        public List<string> Actions { get; } = [];
        public Action<string>? OnAction;
        public int Captures;
        public bool CaptureFailure;
        public Mat? Capture(ScriptExecutionContext context)
        {
            Captures++;
            if (CaptureFailure) return null;
            if (Frames.Count == 0) throw new InvalidOperationException("Test ran beyond the expected frames");
            _current = Frames.Dequeue();
            return new Mat(1, 1, MatType.CV_8UC1, Scalar.Black);
        }
        public bool Matches(string id, Mat frame, ScriptExecutionContext context) => _current.Contains(id);
        public Task ExecuteAsync(string id, ScriptExecutionContext context, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Actions.Add(id);
            OnAction?.Invoke(id);
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        public void Add(params string[] ids) => Frames.Enqueue(ids);
    }

    [Fact]
    public async Task InitialConfirmPrioritizesOkOverHomeAndMayRepeat()
    {
        var runtime = new Runtime();
        runtime.Add(P + "InitialOk", "LastCloudia.Home");
        runtime.Add(P + "InitialOk");
        runtime.Add("LastCloudia.Home");
        await new DailyCollectionSkill(DailyCollectionStage.InitialConfirm, runtime).ExecuteAsync(Context(), null, default);
        Assert.Equal([P + "ConfirmInitialOk", P + "AfterBranch", P + "ConfirmInitialOk", P + "AfterBranch"], runtime.Actions);
        Assert.Equal(3, runtime.Captures);
    }

    [Theory]
    [InlineData("LoginOk1")]
    [InlineData("LoginOk2")]
    public async Task LoginAllowsEitherConfirmationToBeAbsentAndEntryRunsOnce(string ok)
    {
        var runtime = new Runtime();
        runtime.Add(P + ok);
        runtime.Add();
        runtime.Add("LastCloudia.Home");
        await new DailyCollectionSkill(DailyCollectionStage.LoginReward, runtime).ExecuteAsync(Context(), null, default);
        Assert.Equal([P + "EnterLoginReward", P + "Confirm" + ok, P + "AfterBranch", P + "NoMatch"], runtime.Actions);
    }

    [Fact]
    public async Task FriendsExecutesOneCompleteBlockThenHomeExits()
    {
        var runtime = new Runtime(); runtime.Add(P + "FriendGift"); runtime.Add("LastCloudia.Home");
        await new DailyCollectionSkill(DailyCollectionStage.Friends, runtime).ExecuteAsync(Context(), null, default);
        Assert.Equal([P + "EnterFriends", P + "CollectAndSendFriends", P + "AfterBranch"], runtime.Actions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GiftBoxHandlesBrightAndGraySeparately(bool available)
    {
        var runtime = new Runtime();
        if (available) { runtime.Add(P + "GiftClaimEnabled"); runtime.Add(P + "GiftConfirmClose"); }
        else runtime.Add(P + "GiftClaimDisabled");
        await new DailyCollectionSkill(DailyCollectionStage.GiftBox, runtime).ExecuteAsync(Context(), null, default);
        Assert.Equal(available
            ? [P + "EnterGiftBox", P + "ClaimGifts", P + "AfterBranch", P + "ConfirmGiftsAndHome", P + "AfterBranch"]
            : new[] { P + "EnterGiftBox", P + "ReturnHome", P + "AfterBranch" }, runtime.Actions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpeditionChecksConfirmationExactlyOnceBeforeWindowClose(bool confirmation)
    {
        var runtime = new Runtime(); runtime.Add(confirmation ? [P + "ExpeditionConfirmClose"] : []);
        await new DailyCollectionSkill(DailyCollectionStage.Expedition, runtime).ExecuteAsync(Context(), null, default);
        var expected = new List<string> { P + "EnterExpedition", P + "ClaimExpedition" };
        if (confirmation) expected.Add(P + "ConfirmExpedition");
        expected.Add(P + "CloseExpedition");
        Assert.Equal(expected, runtime.Actions);
        Assert.Equal(1, runtime.Captures);
    }

    [Fact]
    public async Task SoulNeverCapturesOrLoops()
    {
        var runtime = new Runtime();
        await new DailyCollectionSkill(DailyCollectionStage.Soul, runtime).ExecuteAsync(Context(), null, default);
        Assert.Equal([P + "EnterSoul", P + "CollectSoul", P + "CloseSoul"], runtime.Actions);
        Assert.Equal(0, runtime.Captures);
    }

    [Fact]
    public async Task RepeatReusesAllThreeBranchesAndEndsAfterYes()
    {
        var runtime = new Runtime();
        runtime.Add("LastCloudia.BattleEvaluateReward"); runtime.Add("LastCloudia.BattleLastResult"); runtime.Add("LastCloudia.BattleAgain");
        await new DailyCollectionSkill(DailyCollectionStage.Repeat, runtime).ExecuteAsync(Context(), null, default);
        Assert.Equal([P + "EnterRepeat", "LastCloudia.ConfirmBattleEvaluateReward", P + "AfterBranch",
            "LastCloudia.ConfirmBattleLastResult", P + "AfterBranch", "LastCloudia.ConfirmBattleAgainYes", P + "AfterBranch"], runtime.Actions);
    }

    [Theory]
    [InlineData(DailyCollectionStage.LoginReward, "EnterLoginReward")]
    [InlineData(DailyCollectionStage.Soul, "CollectSoul")]
    [InlineData(DailyCollectionStage.Expedition, "ClaimExpedition")]
    [InlineData(DailyCollectionStage.InitialConfirm, "AfterBranch")]
    public async Task CancellationNeverRunsTheFollowingAction(DailyCollectionStage stage, string cancelAt)
    {
        using var cts = new CancellationTokenSource();
        var runtime = new Runtime(); runtime.Add(P + "InitialOk");
        runtime.OnAction = id => { if (id == P + cancelAt) cts.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyCollectionSkill(stage, runtime).ExecuteAsync(Context(), null, cts.Token));
        Assert.Equal(P + cancelAt, runtime.Actions.Last());
        Assert.DoesNotContain(P + "CloseSoul", runtime.Actions);
        Assert.DoesNotContain(P + "CloseExpedition", runtime.Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnmatchedOrUnavailableFramesWaitUntilUserCancelsWithoutLogFlood(bool captureFailure)
    {
        using var cts = new CancellationTokenSource();
        var runtime = new Runtime { CaptureFailure = captureFailure };
        for (var i = 0; i < 5; i++) runtime.Add();
        runtime.OnAction = _ => { if (runtime.Actions.Count == 5) cts.Cancel(); };
        var logs = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DailyCollectionSkill(DailyCollectionStage.InitialConfirm, runtime).ExecuteAsync(Context(logs), null, cts.Token));
        Assert.All(runtime.Actions, id => Assert.Equal(P + "NoMatch", id));
        Assert.InRange(logs.Count, 1, 2);
    }

    private static string Root => Path.Combine(AppContext.BaseDirectory, "RuleTemplates");

    [Fact]
    public void PresetOrdersAllSevenSkillsAndUnconfiguredAssetsBlockRunButLoadForEditing()
    {
        var script = GameTaskScript.LoadLinear(Path.Combine(Root, "LastCloudia", "Scripts", "DailyCollection.json"));
        var skillIds = script.Steps.Select(s => s.Action!.Parameters["SkillName"]!.ToString()).ToArray();
        Assert.Equal(Enum.GetValues<DailyCollectionStage>().Select(s => P + s), skillIds);
        var conditions = new ConditionLibrary(Root); var blocks = new ActionBlockLibrary(Root);
        Assert.Empty(conditions.LoadGame("LastCloudia")); Assert.Empty(blocks.LoadGame("LastCloudia"));
        var error = Assert.Throws<InvalidOperationException>(() => GameTaskScript.Validate(script, conditions, blocks, AppContext.BaseDirectory));
        Assert.Contains(P + "InitialOk", error.Message);
        Assert.Contains(P + "EnterSoul", error.Message);
        Assert.False(conditions.Require(P + "InitialOk", "test", "test").IsConfigured);
        var resources = new SharedScriptResources(conditions, blocks, InstructionHandlerRegistry.CreateDefault());
        Assert.Throws<InvalidOperationException>(() => resources.ResolveBlock(P + "EnterSoul", "test"));
    }

    [Fact]
    public void ConfiguredFlagsRoundTripAndSnapshotsDoNotFollowEdits()
    {
        Assert.True(JsonConvert.DeserializeObject<VisualConditionSpec>("{}")!.IsConfigured);
        Assert.True(JsonConvert.DeserializeObject<ActionBlock>("{}")!.IsConfigured);
        var conditions = new ConditionLibrary(Root); var blocks = new ActionBlockLibrary(Root);
        conditions.LoadGame("LastCloudia"); blocks.LoadGame("LastCloudia");
        var copy = conditions.Snapshot(); var blockCopy = blocks.Snapshot();
        conditions.Require(P + "InitialOk", "test", "test").IsConfigured = true;
        blocks.Require(P + "EnterSoul", "test").IsConfigured = true;
        Assert.False(copy.Require(P + "InitialOk", "test", "test").IsConfigured);
        Assert.False(blockCopy.Require(P + "EnterSoul", "test").IsConfigured);
    }

    [Fact]
    public void WaitsAndSharedFinalClicksKeepTheirExactSemantics()
    {
        var blocks = new ActionBlockLibrary(Root); blocks.LoadGame("LastCloudia");
        Assert.Equal(1000, ActionSpecMapper.ToInstruction(blocks.Require(P + "AfterBranch", "test").Steps[0]).WaitTimeMilliseconds);
        Assert.Equal(500, ActionSpecMapper.ToInstruction(blocks.Require(P + "NoMatch", "test").Steps[0]).WaitTimeMilliseconds);
        var final = blocks.Require("LastCloudia.ConfirmBattleLastResult", "test").Steps.Select(ActionSpecMapper.ToInstruction).ToArray();
        Assert.Equal(3, final.Length);
        Assert.True(final[0].UseCurrentMousePosition); Assert.True(final[2].UseCurrentMousePosition);
        Assert.Equal(5, final[0].ClickCount); Assert.Equal(5, final[2].ClickCount);
        Assert.Equal(300, final[0].ClickIntervalMs); Assert.Equal(2000, final[1].WaitTimeMilliseconds);
        var roundTrip = ActionSpecMapper.ToInstruction(ActionSpecMapper.ToActionSpec(final[0]));
        Assert.True(roundTrip.UseCurrentMousePosition); Assert.Equal(5, roundTrip.ClickCount); Assert.Equal(300, roundTrip.ClickIntervalMs);
    }

    private sealed class StageHandler(Runtime runtime, List<DailyCollectionStage> completed) : IInstructionHandler
    {
        public CommandType CommandType => CommandType.CallSkill;
        public async Task ExecuteAsync(Instruction instruction, ScriptExecutionContext context, CancellationToken ct)
        {
            var stage = Enum.Parse<DailyCollectionStage>(instruction.SkillName![P.Length..]);
            await new DailyCollectionSkill(stage, runtime).ExecuteAsync(context, null, ct);
            completed.Add(stage);
        }
    }

    [Fact]
    public async Task WholeScriptRunsSevenStagesInOrderAndStopsAfterContinue()
    {
        var temp = Path.Combine(Path.GetTempPath(), "AutoFlowDaily_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var sourceConditions = new ConditionLibrary(Root); var sourceBlocks = new ActionBlockLibrary(Root);
            sourceConditions.LoadGame("LastCloudia"); sourceBlocks.LoadGame("LastCloudia");
            var conditions = new ConditionLibrary(temp); var blocks = new ActionBlockLibrary(temp);
            var image = Path.Combine(temp, "fixture.png");
            using (var pixel = new Mat(2, 2, MatType.CV_8UC3, Scalar.White)) pixel.SaveImage(image);
            foreach (var original in sourceConditions.All)
            {
                var condition = GameTaskScript.Copy(original);
                if (!condition.IsConfigured)
                {
                    condition.TemplatePath = image;
                    condition.RegionX1 = condition.RegionY1 = 0;
                    condition.RegionX2 = condition.RegionY2 = 2;
                    condition.IsConfigured = true;
                }
                else condition.TemplatePath = original.EffectiveTemplatePath;
                conditions.Save(condition, "LastCloudia");
            }
            foreach (var original in sourceBlocks.All.OrderBy(b => b.ComposedSteps.Count > 0))
            {
                var block = GameTaskScript.Copy(original); block.IsConfigured = true;
                blocks.Save(block, "LastCloudia");
            }
            var script = GameTaskScript.LoadLinear(Path.Combine(Root, "LastCloudia", "Scripts", "DailyCollection.json"));
            GameTaskScript.Validate(script, conditions, blocks, AppContext.BaseDirectory);
            var runtime = new Runtime();
            runtime.Add("LastCloudia.Home");
            runtime.Add(P + "LoginOk1"); runtime.Add("LastCloudia.Home");
            runtime.Add(P + "FriendGift"); runtime.Add("LastCloudia.Home");
            runtime.Add(P + "GiftClaimDisabled");
            runtime.Add(P + "ExpeditionConfirmClose");
            runtime.Add("LastCloudia.BattleEvaluateReward"); runtime.Add("LastCloudia.BattleLastResult"); runtime.Add("LastCloudia.BattleAgain");
            var completed = new List<DailyCollectionStage>();
            var handlers = new InstructionHandlerRegistry(); handlers.Register(new StageHandler(runtime, completed));
            await new ScriptInterpreter(handlers, conditions, blocks).ExecuteAsync(script, Context());
            Assert.Equal(Enum.GetValues<DailyCollectionStage>(), completed);
            Assert.Empty(runtime.Frames);
            Assert.Equal(P + "AfterBranch", runtime.Actions.Last());
        }
        finally { Directory.Delete(temp, true); }
    }

    [Fact]
    public async Task OrdinaryEditorExecutionPreflightsAllStagesBeforeAnyInput()
    {
        var conditions = new ConditionLibrary(Root); var blocks = new ActionBlockLibrary(Root);
        conditions.LoadGame("LastCloudia"); blocks.LoadGame("LastCloudia");
        var runtime = new Runtime(); var completed = new List<DailyCollectionStage>();
        var handlers = new InstructionHandlerRegistry(); handlers.Register(new StageHandler(runtime, completed));
        var script = GameTaskScript.LoadLinear(Path.Combine(Root, "LastCloudia", "Scripts", "DailyCollection.json"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ScriptInterpreter(handlers, conditions, blocks).ExecuteAsync(script, Context()));
        Assert.Empty(runtime.Actions); Assert.Empty(completed); Assert.Equal(0, runtime.Captures);
    }

    [Fact]
    public void MarkingPlaceholderReadyDoesNotBypassImageOrRegionValidation()
    {
        var condition = new VisualConditionSpec { Id = P + "InitialOk", IsConfigured = true, TemplatePath = "missing-image.png" };
        Assert.Throws<FileNotFoundException>(() => ResourceConfiguration.ValidateCondition(condition));
        condition.TemplatePath = Path.Combine(Root, "LastCloudia", "images", "home.png");
        Assert.Throws<InvalidOperationException>(() => ResourceConfiguration.ValidateCondition(condition));
    }}
