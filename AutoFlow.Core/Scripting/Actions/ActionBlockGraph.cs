namespace AutoFlow.Core.Scripting.Actions;

/// <summary>One bounded reference walker shared by execution, saving and resource browsing.</summary>
public static class ActionBlockGraph
{
    public const int MaxDepth = 32;
    public const int MaxActions = 10000;
    public sealed record Atom(ActionSpec Action, string Origin);
    public sealed record Discovery(IReadOnlyList<string> Blocks, IReadOnlyList<string> Conditions, IReadOnlyList<string> Errors);

    public static List<Atom> Expand(IReadOnlyList<ScriptStep> steps, Func<string, ActionBlock> resolve,
        string origin, bool requireConfigured = true)
    {
        var atoms = new List<Atom>();
        Walk(steps, resolve, origin, requireConfigured, [], atoms, null, null);
        return atoms;
    }

    public static Discovery Discover(IEnumerable<string> roots, Func<string, ActionBlock> resolve)
    {
        var blocks = new List<string>(); var conditions = new List<string>(); var errors = new List<string>();
        foreach (var id in roots)
        {
            var atoms = new List<Atom>();
            Walk([ScriptStep.FromBlock(id)], resolve, "关联资源", false, [], atoms, blocks, errors);
            foreach (var atom in atoms)
                if (atom.Action.Parameters.TryGetValue(ActionSpecMapper.ConditionRefKey, out var value) &&
                    !string.IsNullOrWhiteSpace(value?.ToString()) && !conditions.Contains(value!.ToString()!, StringComparer.OrdinalIgnoreCase))
                    conditions.Add(value.ToString()!);
        }
        return new(blocks, conditions, errors.Distinct().ToArray());
    }

    private static void Walk(IReadOnlyList<ScriptStep> steps, Func<string, ActionBlock> resolve, string origin,
        bool configured, List<string> path, List<Atom> atoms, List<string>? blocks, List<string>? errors)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var location = path.Count == 0 ? $"{origin} 步骤 {i}" : $"{origin} 第 {i} 步";
            try
            {
                var step = steps[i] ?? throw new ActionBlockResolutionException($"{location} 是空步骤。");
                step.Validate(location);
                if (step.Action is { } action)
                {
                    if (atoms.Count >= MaxActions) throw new ActionBlockResolutionException($"{location} 展开超过 {MaxActions} 条动作。");
                    atoms.Add(new(action, location));
                    continue;
                }
                var id = step.BlockRef!.BlockId;
                if (blocks is not null && !blocks.Contains(id, StringComparer.OrdinalIgnoreCase)) blocks.Add(id);
                if (path.Contains(id, StringComparer.OrdinalIgnoreCase))
                    throw new ActionBlockResolutionException($"{location} 循环引用：{string.Join(" → ", path.Append(id))}");
                if (path.Count >= MaxDepth) throw new ActionBlockResolutionException($"{location} 引用深度超过 {MaxDepth} 层。");
                var block = resolve(id);
                if (configured && !block.IsConfigured)
                    throw new InvalidOperationException($"{location} 动作块待配置：{block.Name} ({block.Id})");
                var children = block.EffectiveSteps();
                if (configured && children.Count == 0) throw new ActionBlockResolutionException($"{location} 动作块 {id} 为空。");
                path.Add(id);
                try { Walk(children, resolve, $"{location} → 动作块 '{id}'", configured, path, atoms, blocks, errors); }
                finally { path.RemoveAt(path.Count - 1); }
            }
            catch (Exception ex) when (errors is not null)
            {
                errors.Add($"{location}: {ex.Message}");
                if (atoms.Count >= MaxActions) return;
            }
            catch (ActionBlockResolutionException ex)
            {
                throw new ActionBlockResolutionException($"{location}: {ex.Message}");
            }
        }
    }
}
