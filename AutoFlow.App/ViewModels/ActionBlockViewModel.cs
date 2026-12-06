using System.Collections.ObjectModel;
using AutoFlow.App.Common;
using AutoFlow.Core.Scripting.Actions;
using AutoFlow.Core.Scripting.Conditions;

namespace AutoFlow.App.ViewModels;

/// <summary>
/// Editable wrapper around a shared <see cref="ActionBlock"/>.
///
/// <para>Unlike <see cref="ConditionViewModel"/>, this does NOT edit the model in place. A block's
/// steps are an ordered list, and mutating the library's list as the user reorders rows would let
/// a half-finished edit reach any script that expands the block. Edits accumulate in
/// <see cref="Steps"/> and are pushed to the model by <see cref="ApplyToModel"/> on save.</para>
/// </summary>
public sealed class ActionBlockViewModel : ObservableObject
{
    private readonly ActionBlock _model;
    private bool _composed;

    public ActionBlockViewModel(
        ActionBlock model,
        Func<string, VisualConditionSpec?>? lookupCondition = null,
        Func<string, ActionBlock?>? lookupBlock = null)
    {
        _model = model;
        _composed = model.ComposedSteps is { Count: > 0 };
        Steps = new ObservableCollection<StepViewModel>(model.EffectiveSteps().Select(step =>
            step.BlockRef is { } reference
                ? StepViewModel.ForBlock(reference.BlockId, reference.Alias, lookupCondition, lookupBlock)
                : StepViewModel.ForAction(ActionSpecMapper.ToInstruction(step.Action!), lookupCondition, lookupBlock, ReadConditionRef(step.Action!))));
        Steps.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(StepCount));
            OnPropertyChanged(nameof(DisplayText));
        };
    }

    public ActionBlock Model => _model;
    public bool IsConfigured
    {
        get => _model.IsConfigured;
        set { _model.IsConfigured = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// Id is read-only, for the same reason a condition's is: renaming it would break every step
    /// pointing at the old value, and the rename would look like it succeeded.
    /// </summary>
    public string Id => _model.Id;

    public string Name
    {
        get => _model.Name;
        set { _model.Name = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayText)); OnPropertyChanged(nameof(DisplayName)); }
    }

    public string? Description
    {
        get => _model.Description;
        set { _model.Description = value; OnPropertyChanged(); }
    }

    /// <summary>Ordered atoms and references; references remain references on save.</summary>
    public ObservableCollection<StepViewModel> Steps { get; }

    public int StepCount => Steps.Count;
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;

    public string DisplayText => string.IsNullOrWhiteSpace(Name)
        ? $"{Id} ({StepCount} 步)"
        : $"{Id} — {Name} ({StepCount} 步)";

    /// <summary>
    /// Pushes the edited steps back onto the model, recomputing
    /// <see cref="ActionBlock.ConditionRefs"/> from the steps that actually reference a condition.
    /// Recomputed rather than hand-maintained because a stale dependency list is worse than none:
    /// it makes import-time validation pass for a condition the block no longer uses, and miss
    /// one it now does.
    /// </summary>
    public void ApplyToModel()
    {
        var steps = Steps.Select(step => step.ToScriptStep()).ToList();
        _composed |= steps.Any(step => step.BlockRef is not null);
        _model.Steps = _composed ? [] : steps.Select(step => step.Action!).ToList();
        _model.ComposedSteps = _composed ? steps : [];
        _model.ConditionRefs = steps.Where(step => step.Action is not null)
            .Select(step => ReadConditionRef(step.Action!)).Where(id => id is not null)
            .Select(id => id!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
    private static string? ReadConditionRef(ActionSpec spec)
        => spec.Parameters.TryGetValue(ActionSpecMapper.ConditionRefKey, out var raw)
            ? raw?.ToString()
            : null;
}
