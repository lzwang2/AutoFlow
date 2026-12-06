using AutoFlow.Core.Scripting;
using OpenCvSharp;

namespace AutoFlow.Core.Skills.LastCloudia.DailyCollection;

public enum DailyCollectionStage { InitialConfirm, LoginReward, Friends, GiftBox, Expedition, Soul, Repeat }

internal interface IDailyCollectionRuntime
{
    Mat? Capture(ScriptExecutionContext context);
    bool Matches(string id, Mat frame, ScriptExecutionContext context);
    Task ExecuteAsync(string blockId, ScriptExecutionContext context, CancellationToken ct);
}

internal sealed class DailyCollectionRuntime : IDailyCollectionRuntime
{
    public Mat? Capture(ScriptExecutionContext context) => context.CaptureFrame();
    private static SharedScriptResources Resources(ScriptExecutionContext context) =>
        context.SharedResources ?? throw new InvalidOperationException("缺少共享资源快照。");
    public bool Matches(string id, Mat frame, ScriptExecutionContext context) =>
        Resources(context).Matches(id, frame, context, "每日登录收菜");
    public async Task ExecuteAsync(string blockId, ScriptExecutionContext context, CancellationToken ct)
    {
        var previous = context.SuppressActionLogging;
        context.SuppressActionLogging = true;
        try { await Resources(context).ExecuteBlockAsync(blockId, "每日登录收菜", context, ct); }
        finally { context.SuppressActionLogging = previous; }
    }
}

/// <summary>One finite stage of the daily task. Conditions and input sequences are shared resources.</summary>
public sealed class DailyCollectionSkill : ISkill
{
    public const string Prefix = "LastCloudia.DailyCollection.";
    private readonly DailyCollectionStage _stage;
    private readonly IDailyCollectionRuntime _runtime;
    private sealed record Branch(string Condition, string? Action, bool Exit = false);
    private static string Id(string suffix) => Prefix + suffix;

    public DailyCollectionSkill(DailyCollectionStage stage) : this(stage, new DailyCollectionRuntime()) { }
    internal DailyCollectionSkill(DailyCollectionStage stage, IDailyCollectionRuntime runtime)
    {
        _stage = stage;
        _runtime = runtime;
    }

    public string Name => Id(_stage.ToString());
    public bool CollectDependencyErrors => true;
    public string Description => _stage switch
    {
        DailyCollectionStage.InitialConfirm => "每日收菜：初始确认",
        DailyCollectionStage.LoginReward => "每日收菜：登录奖励",
        DailyCollectionStage.Friends => "每日收菜：好友收取与赠送",
        DailyCollectionStage.GiftBox => "每日收菜：礼物盒",
        DailyCollectionStage.Expedition => "每日收菜：讨伐奖励",
        DailyCollectionStage.Soul => "每日收菜：魂力回收",
        _ => "每日收菜：周回结束及继续周回"
    };

    private string? Entry => _stage switch
    {
        DailyCollectionStage.LoginReward => "EnterLoginReward",
        DailyCollectionStage.Friends => "EnterFriends",
        DailyCollectionStage.GiftBox => "EnterGiftBox",
        DailyCollectionStage.Expedition => "EnterExpedition",
        DailyCollectionStage.Soul => "EnterSoul",
        DailyCollectionStage.Repeat => "EnterRepeat",
        _ => null
    };

    private Branch[] Branches => _stage switch
    {
        DailyCollectionStage.InitialConfirm => [new(Id("InitialOk"), Id("ConfirmInitialOk")), new("LastCloudia.Home", null, true)],
        DailyCollectionStage.LoginReward => [new(Id("LoginOk1"), Id("ConfirmLoginOk1")), new(Id("LoginOk2"), Id("ConfirmLoginOk2")), new("LastCloudia.Home", null, true)],
        DailyCollectionStage.Friends => [new(Id("FriendGift"), Id("CollectAndSendFriends")), new("LastCloudia.Home", null, true)],
        DailyCollectionStage.GiftBox => [new(Id("GiftClaimEnabled"), Id("ClaimGifts")), new(Id("GiftConfirmClose"), Id("ConfirmGiftsAndHome"), true), new(Id("GiftClaimDisabled"), Id("ReturnHome"), true)],
        DailyCollectionStage.Repeat => [new("LastCloudia.BattleEvaluateReward", "LastCloudia.ConfirmBattleEvaluateReward"), new("LastCloudia.BattleLastResult", "LastCloudia.ConfirmBattleLastResult"), new("LastCloudia.BattleAgain", "LastCloudia.ConfirmBattleAgainYes", true)],
        _ => []
    };

    public IReadOnlyList<SkillResourceReference> SharedResources => Branches.Where(b => b.Action is not null)
        .Select(b => new SkillResourceReference(b.Condition, b.Action!)).ToArray();
    public IReadOnlyList<SkillConditionReference> SharedConditions => Branches.Where(b => b.Action is null)
        .Select(b => new SkillConditionReference(b.Condition))
        .Concat(_stage == DailyCollectionStage.Expedition ? [new SkillConditionReference(Id("ExpeditionConfirmClose"))] : []).ToArray();
    public IReadOnlyList<SkillActionReference> SharedActions
    {
        get
        {
            var ids = new List<SkillActionReference>();
            if (Entry is { } entry) ids.Add(new(Id(entry), SkillActionRole.Entry));
            if (_stage == DailyCollectionStage.Expedition)
                ids.AddRange([new(Id("ClaimExpedition")), new(Id("ConfirmExpedition")), new(Id("CloseExpedition"))]);
            else if (_stage == DailyCollectionStage.Soul)
                ids.AddRange([new(Id("CollectSoul")), new(Id("CloseSoul"))]);
            else ids.AddRange([new(Id("AfterBranch"), SkillActionRole.Wait), new(Id("NoMatch"), SkillActionRole.Wait)]);
            return ids;
        }
    }

    public async Task ExecuteAsync(ScriptExecutionContext context, Dictionary<string, object>? parameters, CancellationToken ct)
    {
        if (parameters is { Count: > 0 }) throw new ArgumentException($"{Name} 不接受参数。");
        ct.ThrowIfCancellationRequested();
        context.ReportProgress(Description);
        context.Log($"{Description}：开始");
        if (Entry is { } entry) await Execute(Id(entry));
        if (_stage == DailyCollectionStage.Expedition)
        {
            await Execute(Id("ClaimExpedition"));
            ct.ThrowIfCancellationRequested();
            using var frame = _runtime.Capture(context);
            if (frame is null || frame.Empty()) throw new InvalidOperationException("讨伐领取确认判断时无法获取画面。");
            if (_runtime.Matches(Id("ExpeditionConfirmClose"), frame, context))
                await Execute(Id("ConfirmExpedition"));
            else context.Log("每日收菜：讨伐无领取确认，跳过");
            await Execute(Id("CloseExpedition"));
        }
        else if (_stage == DailyCollectionStage.Soul)
        {
            await Execute(Id("CollectSoul"));
            await Execute(Id("CloseSoul"));
        }
        else
        {
            string? previous = null;
            var branches = Branches;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                using var frame = _runtime.Capture(context);
                Branch? branch = null;
                if (frame is not null && !frame.Empty())
                    branch = branches.FirstOrDefault(b => _runtime.Matches(b.Condition, frame, context));
                var state = frame is null || frame.Empty() ? "抓帧失败" : branch?.Condition ?? "未命中";
                if (state != previous && state != "未命中") context.Log($"{Description}：{state}");
                previous = state;
                if (branch is null) { await Execute(Id("NoMatch")); continue; }
                if (branch.Action is { } action)
                {
                    await Execute(action);
                    await Execute(Id("AfterBranch"));
                }
                if (branch.Exit) break;
            }
        }
        ct.ThrowIfCancellationRequested();
        context.Log($"{Description}：完成");

        async Task Execute(string block)
        {
            ct.ThrowIfCancellationRequested();
            await _runtime.ExecuteAsync(block, context, ct);
            ct.ThrowIfCancellationRequested();
        }
    }
}
