using System.Collections.ObjectModel;
using AutoFlow.App.Common;
using AutoFlow.Core.Skills;
using AutoFlow.Core.Scripting.Actions;

namespace AutoFlow.App.ViewModels;

public sealed partial class MainViewModel
{
    private sealed record ResourceFilter(string Name, string SkillId, string[] Ids);
    private ResourceFilter? _conditionResourceFilter;
    private ResourceFilter? _actionResourceFilter;
    // Conditions opened through a skill are temporary views, not additions to the normal list.
    // Keep their actual editor objects here so hidden edits still participate in save/protection.
    private readonly Dictionary<string, ConditionViewModel> _relatedConditionEditors = new(StringComparer.OrdinalIgnoreCase);
    private bool _rebuildingResourceViews;
    private bool _skipGameEditorProtection;
    private string _conditionGraphErrors = string.Empty;
    private string _actionGraphErrors = string.Empty;

    public ObservableCollection<ConditionViewModel> VisibleLibraryConditions { get; } = new();
    public ObservableCollection<ActionBlockViewModel> VisibleLibraryActionBlocks { get; } = new();
    internal IEnumerable<ConditionViewModel> AllEditableConditions => LibraryConditions
        .Concat(_relatedConditionEditors.Values).DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase);
    public bool IsConditionResourceFiltered => _conditionResourceFilter is not null;
    public bool IsActionResourceFiltered => _actionResourceFilter is not null;
    public string ConditionResourceSource => _conditionResourceFilter?.Name ?? string.Empty;
    public string ActionResourceSource => _actionResourceFilter?.Name ?? string.Empty;
    public string ConditionResourceSkillId => _conditionResourceFilter?.SkillId ?? string.Empty;
    public string ActionResourceSkillId => _actionResourceFilter?.SkillId ?? string.Empty;
    public string ConditionResourceMessage => DescribeFilter(_conditionResourceFilter, VisibleLibraryConditions.Select(c => c.Id), "条件") + _conditionGraphErrors;
    public string ActionResourceMessage => DescribeFilter(_actionResourceFilter, VisibleLibraryActionBlocks.Select(b => b.Id), "动作") + _actionGraphErrors;
    public RelayCommand ClearConditionResourceFilterCommand { get; private set; } = null!;
    public RelayCommand ClearActionResourceFilterCommand { get; private set; } = null!;

    private void InitializeResourceViews()
    {
        ClearConditionResourceFilterCommand = new RelayCommand(ClearConditionResourceFilter, () => IsConditionResourceFiltered);
        ClearActionResourceFilterCommand = new RelayCommand(ClearActionResourceFilter, () => IsActionResourceFiltered);
        LibraryConditions.CollectionChanged += (_, _) => { if (!_rebuildingResourceViews) RefreshConditionResourceView(); };
        LibraryActionBlocks.CollectionChanged += (_, _) => { if (!_rebuildingResourceViews) RefreshActionResourceView(); };
    }

    private static string DescribeFilter(ResourceFilter? filter, IEnumerable<string> visibleIds, string kind)
    {
        if (filter is null) return string.Empty;
        if (filter.Ids.Length == 0) return $"此技能未声明关联{kind}";
        var available = visibleIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = filter.Ids.Where(id => !available.Contains(id)).ToArray();
        return missing.Length == 0 ? $"关联{kind}：{available.Count} 项" : $"缺失{kind}：{string.Join("、", missing)}";
    }

    private void EditSkillResources(bool conditions)
    {
        if (SelectedSkill is not { } skill) return;
        var label = SelectedStep?.Action?.Model.Notes;
        if (string.IsNullOrWhiteSpace(label)) label = string.IsNullOrWhiteSpace(skill.Description) ? skill.Name : skill.Description;
        foreach (var editor in LibraryActionBlocks) editor.ApplyToModel();
        var graph = DiscoverSkillResources(skill);
        if (conditions)
        {
            var ids = skill.SharedResources.Select(r => r.ConditionId).Concat(skill.SharedConditions.Select(r => r.ConditionId)).Concat(graph.Conditions)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            _conditionGraphErrors = FormatGraphErrors(graph.Errors);
            foreach (var id in ids)
            {
                if (AllEditableConditions.Any(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
                if (LookupCondition(id) is { } condition) _relatedConditionEditors[id] = new ConditionViewModel(condition);
            }
            var sameSource = _conditionResourceFilter?.SkillId == skill.Name;
            if (!sameSource) SelectedLibraryCondition = null;
            _conditionResourceFilter = new(label!, skill.Name, ids);
            RefreshConditionResourceView();
            SelectedTabIndex = ConditionTabIndex;
        }
        else
        {
            var ids = graph.Blocks.ToArray();
            _actionGraphErrors = FormatGraphErrors(graph.Errors);
            var sameSource = _actionResourceFilter?.SkillId == skill.Name;
            if (!sameSource) SelectedLibraryActionBlock = null;
            _actionResourceFilter = new(label!, skill.Name, ids);
            RefreshActionResourceView();
            SelectedTabIndex = ActionBlockTabIndex;
        }
    }

    private ActionBlockGraph.Discovery DiscoverSkillResources(ISkill skill)
    {
        var roots = skill.SharedResources.Select(r => new SkillActionReference(r.ActionBlockId, r.ActionRole))
            .Concat(skill.SharedActions).OrderBy(r => r.Role).Select(r => r.ActionBlockId).Distinct(StringComparer.OrdinalIgnoreCase);
        return ActionBlockGraph.Discover(roots, id => LookupActionBlock(id) ?? throw new ActionBlockResolutionException($"缺失动作块：{id}"));
    }
    private static string FormatGraphErrors(IReadOnlyList<string> errors) => errors.Count == 0 ? string.Empty : "\n" + string.Join("\n", errors);

    private void RefreshCompositionFilters()
    {
        foreach (var editor in LibraryActionBlocks) editor.ApplyToModel();
        if (_actionResourceFilter is { } actionFilter && SkillRegistry.Instance.GetSkill(actionFilter.SkillId) is { } actionSkill)
        {
            var graph = DiscoverSkillResources(actionSkill);
            _actionResourceFilter = actionFilter with { Ids = graph.Blocks.ToArray() };
            _actionGraphErrors = FormatGraphErrors(graph.Errors);
            RefreshActionResourceView();
        }
        if (_conditionResourceFilter is { } conditionFilter && SkillRegistry.Instance.GetSkill(conditionFilter.SkillId) is { } conditionSkill)
        {
            var graph = DiscoverSkillResources(conditionSkill);
            var ids = conditionSkill.SharedResources.Select(r => r.ConditionId).Concat(conditionSkill.SharedConditions.Select(r => r.ConditionId))
                .Concat(graph.Conditions).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var id in ids)
                if (!AllEditableConditions.Any(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) && LookupCondition(id) is { } condition)
                    _relatedConditionEditors[id] = new ConditionViewModel(condition);
            _conditionResourceFilter = conditionFilter with { Ids = ids };
            _conditionGraphErrors = FormatGraphErrors(graph.Errors);
            RefreshConditionResourceView();
        }
    }
    private void ClearConditionResourceFilter()
    {
        _conditionResourceFilter = null;
        _conditionGraphErrors = string.Empty;
        RefreshConditionResourceView();
    }
    private void ClearActionResourceFilter()
    {
        _actionResourceFilter = null;
        _actionGraphErrors = string.Empty;
        RefreshActionResourceView();
    }
    private void ClearResourceFilters()
    {
        ClearConditionResourceFilter();
        ClearActionResourceFilter();
    }

    private void RefreshConditionResourceView()
    {
        var selected = SelectedLibraryCondition;
        var editors = AllEditableConditions.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var visible = _conditionResourceFilter is null ? LibraryConditions.ToArray()
            : _conditionResourceFilter.Ids.Where(editors.ContainsKey).Select(id => editors[id]).ToArray();
        UpdateResourceList(VisibleLibraryConditions, visible);
        SelectedLibraryCondition = selected is not null && visible.Contains(selected) ? selected : visible.FirstOrDefault();
        OnPropertyChanged(nameof(IsConditionResourceFiltered));
        OnPropertyChanged(nameof(ConditionResourceSource));
        OnPropertyChanged(nameof(ConditionResourceSkillId));
        OnPropertyChanged(nameof(ConditionResourceMessage));
        OnPropertyChanged(nameof(ConditionWorkingSetSummary));
        CommandManagerRefresh();
    }
    private void RefreshActionResourceView()
    {
        var selected = SelectedLibraryActionBlock;
        var editors = LibraryActionBlocks.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
        var visible = _actionResourceFilter is null ? LibraryActionBlocks.ToArray()
            : _actionResourceFilter.Ids.Where(editors.ContainsKey).Select(id => editors[id]).ToArray();
        UpdateResourceList(VisibleLibraryActionBlocks, visible);
        SelectedLibraryActionBlock = selected is not null && visible.Contains(selected) ? selected : visible.FirstOrDefault();
        OnPropertyChanged(nameof(IsActionResourceFiltered));
        OnPropertyChanged(nameof(ActionResourceSource));
        OnPropertyChanged(nameof(ActionResourceSkillId));
        OnPropertyChanged(nameof(ActionResourceMessage));
        CommandManagerRefresh();
    }

    private static void UpdateResourceList<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
    {
        // Avoid clearing unchanged lists: it would discard a valid selection and pending crop.
        for (var i = target.Count - 1; i >= 0; i--)
            if (!desired.Contains(target[i])) target.RemoveAt(i);
        for (var i = 0; i < desired.Count; i++)
        {
            var oldIndex = target.IndexOf(desired[i]);
            if (oldIndex < 0) target.Insert(i, desired[i]);
            else if (oldIndex != i) target.Move(oldIndex, i);
        }
    }
}
