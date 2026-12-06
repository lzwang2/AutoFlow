using AutoFlow.App.Common;
using AutoFlow.App.Views;
using AutoFlow.Core.Scripting;
using AutoFlow.Core.Scripting.Actions;
using System.Windows;

namespace AutoFlow.App.ViewModels;

public sealed partial class MainViewModel
{
    public RelayCommand InsertBlockReferenceCommand { get; private set; } = null!;
    public RelayCommand EditReferencedBlockCommand { get; private set; } = null!;

    private void InitializeBlockCompositionCommands()
    {
        InsertBlockReferenceCommand = new RelayCommand(InsertBlockReference, () => SelectedLibraryActionBlock is not null && !IsRunning);
        EditReferencedBlockCommand = new RelayCommand(EditReferencedBlock, () => SelectedBlockStep?.IsBlockRef == true && !IsRunning);
    }

    private void InsertBlockReference()
    {
        var parent = SelectedLibraryActionBlock;
        if (parent is null) return;
        var candidates = LibraryActionBlocks.Where(b => b.Id != parent.Id).Select(b => new LibraryPickerItem
        { Id = b.Id, Name = b.Name, Detail = $"{b.StepCount} 步" }).ToList();
        var chosen = LibraryPickerDialog.Show("插入共享动作块", "选择要引用的动作块：", candidates, "保持引用；坐标和等待在目标动作块中编辑。");
        if (chosen is null) return;
        try { InsertBlockReferences(chosen); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "无法插入引用", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    internal void InsertBlockReferences(IEnumerable<string> ids)
    {
        var parent = SelectedLibraryActionBlock ?? throw new InvalidOperationException("未选择动作块。");
        var index = SelectedBlockStep is null ? parent.Steps.Count : parent.Steps.IndexOf(SelectedBlockStep) + 1;
        var inserted = ids.Select(id => StepViewModel.ForBlock(id, null, LookupCondition, LookupActionBlock)).ToArray();
        try
        {
            foreach (var step in inserted) parent.Steps.Insert(index++, step);
            foreach (var editor in LibraryActionBlocks) editor.ApplyToModel();
            _actionBlockLibrary.ValidateStructure(parent.Model, _conditionLibrary);
        }
        catch
        {
            foreach (var step in inserted) parent.Steps.Remove(step);
            parent.ApplyToModel();
            throw;
        }
        SelectedBlockStep = inserted.LastOrDefault() ?? SelectedBlockStep;
        RefreshCompositionFilters();
    }

    private void EditReferencedBlock()
    {
        var id = SelectedBlockStep?.BlockId;
        if (id is null) return;
        var target = LibraryActionBlocks.FirstOrDefault(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            MessageBox.Show($"找不到引用的动作块：{id}", "引用缺失", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_actionResourceFilter is not null)
        {
            RefreshCompositionFilters();
            if (!VisibleLibraryActionBlocks.Contains(target))
                _actionResourceFilter = _actionResourceFilter with { Ids = _actionResourceFilter.Ids.Append(id).ToArray() };
        }
        RefreshActionResourceView();
        SelectedLibraryActionBlock = target;
    }
}
