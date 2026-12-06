using AutoFlow.Core.Scripting.Actions;
using AutoFlow.Core.Scripting.Conditions;
using AutoFlow.Core.Scripting.Handlers;
using AutoFlow.Core.Scripting.Instructions;
using OpenCvSharp;
using AutoFlow.Core.Skills;

namespace AutoFlow.Core.Scripting;

/// <summary>Private library snapshots shared by rules and skills for one execution.</summary>
public sealed class SharedScriptResources
{
    private readonly ConditionLibrary _conditions;
    private readonly ActionBlockLibrary _blocks;
    private readonly InstructionSequenceExecutor _executor;

    public SharedScriptResources(ConditionLibrary? conditions, ActionBlockLibrary? blocks, InstructionHandlerRegistry handlers)
    {
        _conditions = (conditions ?? new ConditionLibrary()).Snapshot();
        _blocks = (blocks ?? new ActionBlockLibrary()).Snapshot();
        _executor = new InstructionSequenceExecutor(handlers);
    }

    public bool Matches(string id, Mat frame, ScriptExecutionContext context, string owner)
        => VisualConditionEvaluator.Evaluate(_conditions.Require(id, owner, "技能条件"), frame, context) is not null;

    public List<ExpandedStep> ResolveBlock(string id, string owner)
        => new ScriptStepExpander(_conditions, _blocks).Expand([ScriptStep.FromBlock(id)], owner, owner);

    public Task ExecuteBlockAsync(string id, string owner, ScriptExecutionContext context, CancellationToken ct)
        => _executor.ExecuteAsync(ResolveBlock(id, owner), context, ct);

    public void ValidateSkillDependencies(IEnumerable<ExpandedStep> steps, string? appDirectory = null)
    {
        appDirectory ??= AppContext.BaseDirectory;
        var errors = new List<Exception>();
        var aggregate = false;
        void Check(Action validate) { try { validate(); } catch (Exception ex) { if (!aggregate) throw; errors.Add(ex); } }
        foreach (var step in steps)
        {
            var skill = step.Instruction.CommandType == CommandType.CallSkill
                ? SkillRegistry.Instance.GetSkill(step.Instruction.SkillName?.Trim() ?? "") : null;
            aggregate = skill?.CollectDependencyErrors == true;
            Check(() => ResourceConfiguration.ValidateAction(step.Instruction, step.Origin));
            if (step.Condition is not null) Check(() => ResourceConfiguration.ValidateCondition(step.Condition));
            if (step.Instruction.CommandType != CommandType.CallSkill) continue;
            if (skill is null) continue; // Unknown skills are reported by the caller's skill validation.
            foreach (var dependency in skill.SharedResources)
            {
                Check(() => ValidateConditionImage(dependency.ConditionId, skill.Name, step.Origin));
                Check(() => ValidateBlock(dependency.ActionBlockId, skill.Name));
            }
            foreach (var dependency in skill.SharedActions)
                Check(() => ValidateBlock(dependency.ActionBlockId, skill.Name));
            foreach (var dependency in skill.SharedConditions)
                Check(() => ValidateConditionImage(dependency.ConditionId, skill.Name, step.Origin));
            foreach (var dependency in skill.RequiredFiles)
            {
                var path = Path.Combine(appDirectory, dependency.RelativePath);
                if (!File.Exists(path))
                    Check(() => throw new FileNotFoundException($"技能 {skill.Name} 所需文件缺失: {path}"));
            }
        }
        if (errors.Count == 1) throw errors[0];
        if (errors.Count > 1) throw new InvalidOperationException("资源配置未完成：\n" + string.Join("\n", errors.Select(e => e.Message).Distinct()));
    }

    private void ValidateConditionImage(string id, string owner, string origin)
    {
        var condition = _conditions.Require(id, owner, origin);
        try { ResourceConfiguration.ValidateCondition(condition); }
        catch (FileNotFoundException ex) { throw new FileNotFoundException($"技能 {owner}: {ex.Message}", ex); }
    }

    private void ValidateBlock(string id, string owner)
    {
        var actions = ResolveBlock(id, owner);
        if (actions.Count == 0 || actions.Any(a => a.Instruction.CommandType is not (CommandType.Click or CommandType.WaitTime)))
            throw new InvalidOperationException($"技能 {owner} 动作块 {id} 必须是非空的点击／等待动作序列。");
        foreach (var action in actions)
        {
            ResourceConfiguration.ValidateAction(action.Instruction, action.Origin);
            if (action.Condition is not null) ResourceConfiguration.ValidateCondition(action.Condition);
        }
    }
}
