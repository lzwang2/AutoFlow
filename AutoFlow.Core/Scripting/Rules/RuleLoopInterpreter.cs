using AutoFlow.Core.Scripting.Actions;
using AutoFlow.Core.Scripting.Conditions;
using AutoFlow.Core.Scripting.Handlers;
using OpenCvSharp;

namespace AutoFlow.Core.Scripting.Rules;

/// <summary>
/// Executes a <see cref="RuleScript"/> as a reactive dispatch loop: each tick, capture a
/// frame, evaluate rules top-to-bottom, run the actions of the first matching rule, then
/// repeat. If no rule matches, idle for <see cref="RuleScript.IdleTickMs"/> and re-check.
/// </summary>
public sealed class RuleLoopInterpreter
{
    private readonly InstructionHandlerRegistry _handlerRegistry;
    private readonly ConditionLibrary? _conditions;
    private readonly ActionBlockLibrary? _blocks;

    public RuleLoopInterpreter(
        InstructionHandlerRegistry handlerRegistry,
        ConditionLibrary? conditions = null,
        ActionBlockLibrary? blocks = null)
    {
        _handlerRegistry = handlerRegistry;
        _conditions = conditions;
        _blocks = blocks;
    }

    public async Task ExecuteAsync(
        RuleScript script,
        ScriptExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (script.Rules == null || script.Rules.Count == 0)
        {
            context.Log("规则脚本没有任何规则");
            return;
        }

        context.Log($"开始规则循环: {script.Metadata?.Description ?? "未命名"} ({script.Rules.Count} 条规则)");

        // Resolve every reference before the first frame. A missing condition or action block
        // must fail here, not halfway through a run that has already clicked things.
        var resolved = Resolve(script, context);
        context.SharedResources = new SharedScriptResources(_conditions, _blocks, _handlerRegistry);
        context.SharedResources.ValidateSkillDependencies(resolved.SelectMany(r => r.Actions));

        var firedOnce = new HashSet<int>();
        var idleTick = script.IdleTickMs > 0 ? script.IdleTickMs : 500;
        var tickCount = 0;
        int? previousMatchedIndex = null;
        var noMatchFrameSaved = false; // Track if we've already saved a no-match frame

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var frame = context.CaptureFrame();
            if (frame == null || frame.Empty())
            {
                await Task.Delay(idleTick, cancellationToken);
                continue;
            }

            tickCount++;

            // Debug: save captured frame based on mode
            if (context.EnableFrameDebug && !string.IsNullOrEmpty(context.FrameDebugPath))
            {
                var shouldSave = context.FrameDebugMode switch
                {
                    0 => tickCount == 1, // First frame only
                    1 => false,          // Matched frames only (checked later)
                    2 => false,          // No-match frames only (checked later)
                    _ => false
                };

                if (shouldSave)
                {
                    SaveDebugFrame(context, frame, tickCount, "full", resolved);
                }
            }

            var matchedIndex = EvaluateRules(resolved, context, frame, firedOnce, tickCount == 1);

            if (matchedIndex < 0)
            {
                previousMatchedIndex = -1;
                // Debug: save no-match frame if mode is 2 (no-match only) - only once per loop session
                if (context.EnableFrameDebug && context.FrameDebugMode == 2 && !string.IsNullOrEmpty(context.FrameDebugPath) && !noMatchFrameSaved)
                {
                    SaveDebugFrame(context, frame, tickCount, "nomatch", resolved);
                    noMatchFrameSaved = true;
                }

                // Log every 10 ticks to show the loop is running
                if (tickCount % 10 == 0)
                {
                    context.Log($"循环 tick {tickCount}: 无规则匹配");
                }
                await Task.Delay(idleTick, cancellationToken);
                continue;
            }

            var rule = script.Rules[matchedIndex];
            if (previousMatchedIndex != matchedIndex || context.EnableVerboseLogging)
                context.Log($"Tick {tickCount}: 命中规则 #{matchedIndex} [{rule.Name}]");
            previousMatchedIndex = matchedIndex;

            // Debug: save matched frame if mode is 1 (matched only)
            if (context.EnableFrameDebug && context.FrameDebugMode == 1 && !string.IsNullOrEmpty(context.FrameDebugPath))
            {
                SaveDebugFrame(context, frame, tickCount, "matched", resolved, matchedIndex);
            }

            if (rule.TriggerOnce)
            {
                firedOnce.Add(matchedIndex);
            }

            await RunActionsAsync(resolved[matchedIndex], context, cancellationToken);
        }
    }

    /// <summary>
    /// A rule with its condition and action list already resolved: shared references looked up,
    /// action blocks expanded. Built once per run.
    /// </summary>
    private sealed class ResolvedRule
    {
        public required int Index { get; init; }
        public required Rule Rule { get; init; }

        /// <summary>Null for an unconditional catch-all rule, which always matches.</summary>
        public ConditionExpression? ConditionExpression { get; init; }

        /// <summary>All conditions referenced by the expression, resolved before the first frame.</summary>
        public required IReadOnlyDictionary<string, VisualConditionSpec> Conditions { get; init; }

        public required List<ExpandedStep> Actions { get; init; }
    }

    private List<ResolvedRule> Resolve(RuleScript script, ScriptExecutionContext context)
    {
        var expander = new ScriptStepExpander(_conditions, _blocks);
        var scriptName = script.Metadata?.Name ?? script.Metadata?.Description ?? "规则脚本";
        var resolved = new List<ResolvedRule>(script.Rules.Count);
        var sharedCount = 0;
        var blockRuleCount = 0;

        for (var i = 0; i < script.Rules.Count; i++)
        {
            var rule = script.Rules[i];
            var label = $"规则 #{i} [{rule.Id ?? rule.Name}]";

            var (conditionExpression, conditions) = ResolveCondition(rule, scriptName, label);
            if (rule.UsesSharedCondition)
            {
                sharedCount++;
            }

            List<ExpandedStep> actions;
            if (rule.Steps.Count > 0)
            {
                actions = expander.Expand(rule.Steps, scriptName, label);
                blockRuleCount++;
            }
            else
            {
                actions = rule.Actions
                    .Select((instruction, index) => new ExpandedStep
                    {
                        Instruction = instruction,
                        Condition = null,
                        Origin = $"{label} 动作 {index}"
                    })
                    .ToList();
            }

            resolved.Add(new ResolvedRule
            {
                Index = i,
                Rule = rule,
                ConditionExpression = conditionExpression,
                Conditions = conditions,
                Actions = actions
            });
        }

        if (sharedCount > 0 || blockRuleCount > 0)
        {
            context.Log($"  已解析引用: {sharedCount} 条规则使用共享条件, {blockRuleCount} 条规则使用步骤列表");
        }

        WarnOnReferenceSpaceMismatch(script, resolved, context);
        return resolved;
    }

    /// <summary>
    /// Resolves a rule's condition: the shared reference when there is one, otherwise null
    /// for the catch-all case. Returning null is a real outcome here, not a failure —
    /// <c>MultiPlayerGame.rules.json</c> depends on a trailing rule with no condition at all.
    /// </summary>
    private (ConditionExpression? Expression, IReadOnlyDictionary<string, VisualConditionSpec> Conditions)
        ResolveCondition(Rule rule, string scriptName, string label)
    {
        if (!rule.UsesSharedCondition)
            return (null, new Dictionary<string, VisualConditionSpec>(StringComparer.OrdinalIgnoreCase));

        ConditionExpression expression;
        try
        {
            expression = ConditionExpressionParser.Parse(rule.ConditionRef)
                ?? throw new ConditionExpressionParseException("条件表达式为空", 0);
        }
        catch (ConditionExpressionParseException ex)
        {
            throw new InvalidOperationException($"{label} 的条件表达式无效：{rule.ConditionRef}；{ex.Message}", ex);
        }

        if (_conditions is null)
        {
            throw new ConditionResolutionException(
                $"{label} 引用了条件 '{rule.ConditionRef}'，但未提供条件库。");
        }

        var conditions = new Dictionary<string, VisualConditionSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in expression.ConditionIds)
        {
            var condition = _conditions.Require(id, scriptName, label);
            ResourceConfiguration.ValidateCondition(condition);
            conditions[id] = condition;
        }

        return (expression, conditions);
    }

    /// <summary>
    /// Logs a warning when a shared condition's regions were authored against a different
    /// window size than this script declares. Logged rather than thrown: the match may still
    /// succeed, and refusing to run would be worse than a noisy log (FR-10).
    /// </summary>
    private static void WarnOnReferenceSpaceMismatch(
        RuleScript script, List<ResolvedRule> resolved, ScriptExecutionContext context)
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in resolved)
        {
            // A non-null Condition now always comes from the shared library, so no need to
            // check UsesSharedCondition separately.
            foreach (var condition in entry.Conditions.Values)
            {
                var check = ReferenceSpaceValidator.Check(condition, script.OuterWidth, script.OuterHeight);
                if (!check.IsOk && reported.Add(condition.Id)) context.Log($"  [警告] {check.Message}");
            }
        }
    }

    /// <summary>
    /// Returns the index of the first matching rule, or -1 if none matched.
    /// Rules without a ConditionRef are unconditional (always match) and serve as fallback/catch-all.
    /// </summary>
    private static int EvaluateRules(
        List<ResolvedRule> resolved, ScriptExecutionContext context, Mat frame,
        HashSet<int> firedOnce, bool verbose = false)
    {
        // A condition may occur more than once in one expression, or in several rules. Match it
        // once for this captured frame so every occurrence observes exactly the same result.
        var results = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < resolved.Count; i++)
        {
            var entry = resolved[i];
            var rule = entry.Rule;
            if (!rule.Enabled)
            {
                continue;
            }
            if (rule.TriggerOnce && firedOnce.Contains(i))
            {
                continue;
            }

            // Unconditional rule always matches (fallback/catch-all semantics).
            if (entry.ConditionExpression is null)
            {
                return i;
            }

            // Conditional rule: check image match
            if (verbose)
            {
                context.Log(
                    $"  [DEBUG] 尝试匹配规则 #{i} '{rule.Name}', 共享条件 '{rule.ConditionRef}', " +
                    $"条件数: {entry.Conditions.Count}");
            }
            if (entry.ConditionExpression.Evaluate(id =>
                {
                    if (results.TryGetValue(id, out var matched)) return matched;
                    matched = VisualConditionEvaluator.Evaluate(entry.Conditions[id], frame, context) is not null;
                    results[id] = matched;
                    return matched;
                }))
            {
                return i;
            }
        }
        return -1;
    }

    private async Task RunActionsAsync(ResolvedRule entry, ScriptExecutionContext context, CancellationToken cancellationToken)
    {
        var executor = new InstructionSequenceExecutor(_handlerRegistry);
        for (var i = 0; i < entry.Actions.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var step = entry.Actions[i];
            var action = step.Instruction;
            var handler = _handlerRegistry.GetHandler(action.CommandType);
            if (handler == null)
            {
                context.Log($"  跳过动作 {i}: 无处理器 {action.CommandType}");
                continue;
            }

            // Loop jumps are meaningless inside a rule's action list; ignore them.
            context.JumpToIndex = null;

            try
            {
                await executor.ExecuteStepAsync(step, context, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                context.Log($"  动作 {i} ({action.CommandType}) 出错: {ex.Message}");
                // Preserve rule error policy: a failed action still observes its dispatch interval.
                if (action.IntervalToNextInstructionMs > 0)
                    await Task.Delay(action.IntervalToNextInstructionMs, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Dumps the frame plus each rule's cropped region for diagnosis.
    ///
    /// Takes the resolved rules rather than the raw ones: once a rule uses a shared condition
    /// its inline region fields are empty, so reading them here would silently stop producing
    /// region crops for exactly the rules being debugged.
    /// </summary>
    private static void SaveDebugFrame(ScriptExecutionContext context, Mat frame, int tickCount, string suffix, List<ResolvedRule> rules, int? matchedIndex = null)
    {
        try
        {
            Directory.CreateDirectory(context.FrameDebugPath!);
            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            var baseFilename = $"frame_{timestamp}_{suffix}";

            // Save full window capture
            var fullPath = Path.Combine(context.FrameDebugPath!, $"{baseFilename}_full.png");
            frame.SaveImage(fullPath);

            // Save cropped regions for each rule (or only matched rule if specified)
            for (var i = 0; i < rules.Count; i++)
            {
                // If matchedIndex is specified, only save that rule's region
                if (matchedIndex.HasValue && i != matchedIndex.Value)
                {
                    continue;
                }

                var conditionIndex = 0;
                foreach (var condition in rules[i].Conditions.Values)
                {
                    if (!condition.HasRegion) continue;
                    // Same region maths the matcher uses, so the dump shows what was actually searched.
                    using var roi = new Mat(frame, VisualConditionEvaluator.ResolveRegion(condition, frame, context));
                    var regionSuffix = conditionIndex++ == 0 ? $"rule{i}" : $"rule{i}_{conditionIndex - 1}";
                    var regionPath = Path.Combine(context.FrameDebugPath!, $"{baseFilename}_{regionSuffix}_region.png");
                    roi.SaveImage(regionPath);
                }
            }

            if (tickCount == 1)
            {
                var modeDesc = context.FrameDebugMode switch
                {
                    0 => "仅第一帧",
                    1 => "仅匹配帧",
                    2 => "所有帧",
                    _ => "未知模式"
                };
                context.Log($"  [DEBUG] 帧调试已启用 ({modeDesc})，保存到: {context.FrameDebugPath}");
                context.Log($"  [DEBUG] 每帧保存: 完整窗口 + 各规则的裁剪区域");
            }
        }
        catch (Exception ex)
        {
            context.Log($"  [DEBUG] 保存帧失败: {ex.Message}");
        }
    }
}
