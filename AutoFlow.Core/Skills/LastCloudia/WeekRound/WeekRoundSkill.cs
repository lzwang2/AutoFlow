using AutoFlow.Core.Scripting;
using AutoFlow.Core.Skills.LastCloudia.SinglePlayerCore;

namespace AutoFlow.Core.Skills.LastCloudia.WeekRound;

/// <summary>Finite orchestration migrated from activity/week_round/WeekRound.ahk.</summary>
public sealed class WeekRoundSkill : ISkill
{
    public const string SkillName = "LastCloudia.WeekRound";
    public const string RoundsParameter = "rounds";
    public const int DefaultRounds = 4;
    public string Name => SkillName;
    public string Description => "Last Cloudia 周回活动（按指定次数执行单人核心）";
    public IReadOnlyList<SkillResourceReference> SharedResources => SinglePlayerCoreSkill.ResourceDependencies;
    public IReadOnlyList<SkillConditionReference> SharedConditions => SinglePlayerCoreSkill.ConditionDependencies;
    public IReadOnlyList<SkillActionReference> SharedActions { get; } = [new("LastCloudia.ConfirmBattleLastResult")];
    public IReadOnlyList<SkillFileReference> RequiredFiles { get; } =
        new SinglePlayerCoreSkill().RequiredFiles;

    private readonly ISkill? _singlePlayerCore;

    public WeekRoundSkill() { }
    internal WeekRoundSkill(ISkill singlePlayerCore) => _singlePlayerCore = singlePlayerCore;

    public async Task ExecuteAsync(
        ScriptExecutionContext context,
        Dictionary<string, object>? parameters,
        CancellationToken cancellationToken)
    {
        var rounds = DefaultRounds;
        if (parameters is { Count: > 0 })
        {
            if (parameters.Count != 1 || !parameters.TryGetValue(RoundsParameter, out var value))
                throw new ArgumentException("LastCloudia.WeekRound 仅接受 rounds 参数。");

            rounds = value switch
            {
                int count when count > 0 => count,
                long count when count is > 0 and <= int.MaxValue => (int)count,
                _ => throw new ArgumentException("周回次数必须是正整数。")
            };
        }

        var singlePlayerCore = _singlePlayerCore
            ?? SkillRegistry.Instance.GetSkill(SinglePlayerCoreSkill.SkillName)
            ?? throw new InvalidOperationException($"未注册技能: {SinglePlayerCoreSkill.SkillName}");

        for (var index = 0; index < rounds; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var round = index + 1;
            context.ReportProgress($"第 {round}/{rounds} 次单人核心调用");
            context.Log($"WeekRound: 开始第 {round}/{rounds} 次单人核心调用");
            await singlePlayerCore.ExecuteAsync(
                context,
                new Dictionary<string, object>
                {
                    ["again"] = true,
                    ["last_step"] = 1
                },
                cancellationToken);
            context.Log($"WeekRound: 完成第 {round}/{rounds} 次单人核心调用");
        }
    }
}
