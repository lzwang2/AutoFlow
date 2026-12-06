using Newtonsoft.Json;
using AutoFlow.Core.Scripting.Conditions;

namespace AutoFlow.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<RuleViewModel, string> _savedRuleFingerprints = new();
    private readonly Dictionary<string, string> _savedConditionFingerprints =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _savedActionBlockFingerprints =
        new(StringComparer.OrdinalIgnoreCase);
    private List<RuleViewModel> _savedRuleOrder = [];
    private string? _savedLinearFingerprint;

    private static string Fingerprint(object value)
        => JsonConvert.SerializeObject(value, Formatting.None);

    private string CurrentRuleFingerprint(RuleViewModel rule)
        => Fingerprint(rule.ToModel());

    private string CurrentLinearFingerprint()
    {
        var document = BuildLinearDocument();
        document.OuterWidth = ResizeWidth;
        document.OuterHeight = ResizeHeight;
        return Fingerprint(document);
    }

    private string CurrentConditionFingerprint(ConditionViewModel condition)
        => Fingerprint(condition.Model);

    private string CurrentActionBlockFingerprint(ActionBlockViewModel block)
    {
        block.ApplyToModel();
        return Fingerprint(block.Model);
    }

    private void CaptureEditorBaseline()
    {
        ClearResourceFilters();
        _savedRuleFingerprints.Clear();
        foreach (var rule in Rules)
            _savedRuleFingerprints[rule] = CurrentRuleFingerprint(rule);
        _savedRuleOrder = Rules.ToList();

        _savedLinearFingerprint = CurrentLinearFingerprint();
        CaptureLibraryBaselines();
    }

    private void CaptureLibraryBaselines()
    {
        _savedConditionFingerprints.Clear();
        // Opening an existing library condition is browsing, not an edit. Keep the
        // loaded baseline even for conditions not yet added to the working set.
        foreach (var condition in _conditionLibrary.All)
            _savedConditionFingerprints[condition.Id] = Fingerprint(condition);

        _savedActionBlockFingerprints.Clear();
        foreach (var block in LibraryActionBlocks)
            _savedActionBlockFingerprints[block.Id] = CurrentActionBlockFingerprint(block);
    }

    private void MarkRuleClean(RuleViewModel rule)
        => _savedRuleFingerprints[rule] = CurrentRuleFingerprint(rule);

    private void MarkAllRulesClean()
    {
        _savedRuleFingerprints.Clear();
        foreach (var rule in Rules)
            _savedRuleFingerprints[rule] = CurrentRuleFingerprint(rule);
        _savedRuleOrder = Rules.ToList();
    }

    private void MarkLinearClean()
        => _savedLinearFingerprint = CurrentLinearFingerprint();

    private void MarkConditionClean(ConditionViewModel condition)
        => _savedConditionFingerprints[condition.Id] = CurrentConditionFingerprint(condition);

    private void MarkConditionClean(VisualConditionSpec condition)
        => _savedConditionFingerprints[condition.Id] = Fingerprint(condition);

    private void MarkActionBlockClean(ActionBlockViewModel block)
        => _savedActionBlockFingerprints[block.Id] = CurrentActionBlockFingerprint(block);

    private void RemoveConditionBaseline(string id)
        => _savedConditionFingerprints.Remove(id);

    private void RemoveActionBlockBaseline(string id)
        => _savedActionBlockFingerprints.Remove(id);

    private bool HasUnsavedEditorChanges()
    {
        if (!Rules.SequenceEqual(_savedRuleOrder)) return true;
        if (_savedRuleFingerprints.Keys.Any(rule => !Rules.Contains(rule))) return true;
        if (Rules.Any(rule => !_savedRuleFingerprints.TryGetValue(rule, out var saved)
                              || !string.Equals(saved, CurrentRuleFingerprint(rule), StringComparison.Ordinal)))
            return true;

        if (Steps.Count > 0 && !string.Equals(_savedLinearFingerprint, CurrentLinearFingerprint(), StringComparison.Ordinal))
            return true;

        foreach (var condition in AllEditableConditions)
        {
            if (!_savedConditionFingerprints.TryGetValue(condition.Id, out var saved)
                || !string.Equals(saved, CurrentConditionFingerprint(condition), StringComparison.Ordinal))
                return true;
        }

        foreach (var block in LibraryActionBlocks)
        {
            if (!_savedActionBlockFingerprints.TryGetValue(block.Id, out var saved)
                || !string.Equals(saved, CurrentActionBlockFingerprint(block), StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
