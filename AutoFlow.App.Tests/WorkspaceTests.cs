using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutoFlow.App.Services;
using AutoFlow.App.ViewModels;
using AutoFlow.App.Views;
using AutoFlow.Core.Scripting;
using AutoFlow.Core.Scripting.Actions;
using AutoFlow.Core.Scripting.Instructions;
using AutoFlow.Core.Scripting.Rules;
using Newtonsoft.Json;
using Xunit;

namespace AutoFlow.App.Tests;

public sealed class WorkspaceTests
{
    private sealed class Dialogs : IEditorInteraction
    {
        public MessageBoxResult Answer = MessageBoxResult.No;
        public int ConfirmCount;
        public string? Path;
        public string? Error;
        public MessageBoxResult ConfirmReplacement()
        {
            ConfirmCount++;
            return Answer;
        }
        public string? ChooseSavePath(string name) => Path;
        public void ReportSaveFailure(string message) => Error = message;
    }

    private static void OnUi(Func<Task> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async () =>
            {
                try { await test(); }
                catch (Exception ex) { error = ex; }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "STA test timed out");
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void OpenDaily(MainViewModel vm)
    {
        vm.WorkspaceIndex = 1;
        vm.LastCloudia.SelectedModule = Assert.Single(vm.LastCloudia.Modules, m => m.Id == "LastCloudia.DailyCollection");
        vm.OpenGameInEditorCommand.Execute(null);
    }

    [Fact]
    public void RelatedConditionsExcludeOtherEditorsAndClearingRestoresTheOriginalList() => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.Cancel };
        using var vm = new MainViewModel(dialogs);
        OpenDaily(vm);
        var libraries = vm.LastCloudia.LoadLibraries();
        var original = new ConditionViewModel(libraries.Conditions.Require("LastCloudia.Emoji", "test", "test"));
        vm.LibraryConditions.Add(original);
        vm.SelectedStep = vm.Steps[1];
        vm.EditSkillConditionsCommand.Execute(null);
        Assert.Equal(new[] { "LastCloudia.DailyCollection.LoginOk1", "LastCloudia.DailyCollection.LoginOk2", "LastCloudia.Home" }, vm.VisibleLibraryConditions.Select(c => c.Id));
        Assert.Same(original, Assert.Single(vm.LibraryConditions));
        Assert.True(vm.IsConditionResourceFiltered);
        Assert.Equal("登录奖励", vm.ConditionResourceSource);
        vm.ClearConditionResourceFilterCommand.Execute(null);
        Assert.Same(original, Assert.Single(vm.VisibleLibraryConditions));
        Assert.Same(original, vm.SelectedLibraryCondition);
        Assert.False(vm.IsConditionResourceFiltered);
        vm.WorkspaceIndex = 1;
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(0, dialogs.ConfirmCount);
        return Task.CompletedTask;
    });

    [Fact]
    public void RelatedActionOrderIsEntryThenBranchesThenWaitsAndFiltersAreIndependent() => OnUi(() =>
    {
        using var vm = new MainViewModel(new Dialogs()); OpenDaily(vm);
        var total = vm.LibraryActionBlocks.Count;
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillConditionsCommand.Execute(null);
        vm.SelectedStep = vm.Steps[2]; vm.EditSkillActionsCommand.Execute(null);
        Assert.Equal(new[] { "EnterFriends", "CollectAndSendFriends", "ReturnHome", "AfterBranch", "NoMatch" }
            .Select(s => "LastCloudia.DailyCollection." + s), vm.VisibleLibraryActionBlocks.Select(b => b.Id));
        Assert.Equal(total, vm.LibraryActionBlocks.Count);
        Assert.Equal("LastCloudia.DailyCollection.LoginReward", vm.ConditionResourceSkillId);
        Assert.Equal("LastCloudia.DailyCollection.Friends", vm.ActionResourceSkillId);
        vm.ClearActionResourceFilterCommand.Execute(null);
        Assert.False(vm.IsActionResourceFiltered);
        Assert.True(vm.IsConditionResourceFiltered);
        Assert.Equal(total, vm.VisibleLibraryActionBlocks.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public void RepeatedJumpKeepsSelectionAndHiddenEditsRemainProtected() => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.Cancel };
        using var vm = new MainViewModel(dialogs); OpenDaily(vm);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillConditionsCommand.Execute(null);
        var edited = vm.VisibleLibraryConditions[1];
        vm.SelectedLibraryCondition = edited;
        vm.EditSkillConditionsCommand.Execute(null);
        Assert.Same(edited, vm.SelectedLibraryCondition);
        edited.IsConfigured = true;
        vm.ClearConditionResourceFilterCommand.Execute(null);
        Assert.Empty(vm.VisibleLibraryConditions);
        vm.EditSkillConditionsCommand.Execute(null);
        Assert.Same(edited, vm.VisibleLibraryConditions[1]);
        Assert.True(vm.VisibleLibraryConditions[1].IsConfigured);
        vm.ClearConditionResourceFilterCommand.Execute(null);
        vm.WorkspaceIndex = 1; vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.Equal(1, vm.WorkspaceIndex);
        return Task.CompletedTask;
    });

    [Fact]
    public void HiddenActionEditsSurviveScopeChangesAndAreProtected() => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.Cancel };
        using var vm = new MainViewModel(dialogs); OpenDaily(vm);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillActionsCommand.Execute(null);
        var edited = vm.SelectedLibraryActionBlock!;
        edited.Steps[0].Action!.PositionX = 123;
        vm.SelectedStep = vm.Steps[2]; vm.EditSkillActionsCommand.Execute(null);
        Assert.DoesNotContain(edited, vm.VisibleLibraryActionBlocks);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillActionsCommand.Execute(null);
        Assert.Same(edited, vm.VisibleLibraryActionBlocks[0]);
        Assert.Equal(123, edited.Steps[0].Action!.PositionX);
        vm.SelectedStep = vm.Steps[2]; vm.EditSkillActionsCommand.Execute(null);
        vm.WorkspaceIndex = 1; vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(1, dialogs.ConfirmCount);
        return Task.CompletedTask;
    });

    [Fact]
    public void OpeningAnotherDocumentOrChangingGameClearsScopesAndProtectsHiddenChanges() => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.Cancel };
        using var vm = new MainViewModel(dialogs); OpenDaily(vm);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillConditionsCommand.Execute(null); vm.EditSkillActionsCommand.Execute(null);
        vm.WorkspaceIndex = 1; vm.OpenGameInEditorCommand.Execute(null);
        Assert.False(vm.IsConditionResourceFiltered); Assert.False(vm.IsActionResourceFiltered);
        Assert.Equal(0, dialogs.ConfirmCount);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillConditionsCommand.Execute(null);
        vm.VisibleLibraryConditions[0].Name += " changed";
        vm.ClearConditionResourceFilterCommand.Execute(null);
        vm.SelectedGame = "OtherGame";
        Assert.Equal("LastCloudia", vm.SelectedGame);
        Assert.Equal(1, dialogs.ConfirmCount);
        dialogs.Answer = MessageBoxResult.No;
        vm.SelectedGame = "OtherGame";
        Assert.Equal("OtherGame", vm.SelectedGame);
        Assert.False(vm.IsConditionResourceFiltered); Assert.False(vm.IsActionResourceFiltered);
        Assert.Empty(vm.VisibleLibraryConditions);
        return Task.CompletedTask;
    });

    [Fact]
    public void SavingBeforeReplacementIncludesHiddenTemporaryConditions() => OnUi(() =>
    {
        var scriptPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AutoFlow-related-save-" + Guid.NewGuid().ToString("N") + ".json");
        var game = "RelatedResourceTest_" + Guid.NewGuid().ToString("N");
        var gameRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "RuleTemplates", game));
        Assert.StartsWith(System.IO.Path.GetFullPath(AppContext.BaseDirectory), gameRoot, StringComparison.OrdinalIgnoreCase);
        try
        {
            var dialogs = new Dialogs { Answer = MessageBoxResult.Yes, Path = scriptPath };
            using var vm = new MainViewModel(dialogs);
            vm.SelectedGame = game;
            var library = (AutoFlow.Core.Scripting.Conditions.ConditionLibrary)typeof(MainViewModel)
                .GetField("_conditionLibrary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(vm)!;
            var id = game + ".Temporary";
            var resourcePath = library.Save(new AutoFlow.Core.Scripting.Conditions.VisualConditionSpec { Id = id, Name = "Original", IsConfigured = false }, game);
            SelectResourceSkill(vm, new ResourceSkill { SharedConditions = [new(id)] });
            vm.EditSkillConditionsCommand.Execute(null);
            var edited = Assert.Single(vm.VisibleLibraryConditions);
            edited.Name = "Saved while hidden";
            vm.ClearConditionResourceFilterCommand.Execute(null);
            Assert.Empty(vm.VisibleLibraryConditions);
            vm.SelectedTabIndex = MainViewModel.LinearTabIndex;
            vm.NewScriptCommand.Execute(null);
            Assert.Equal(1, dialogs.ConfirmCount);
            Assert.Null(dialogs.Error);
            Assert.Equal("Saved while hidden", JsonConvert.DeserializeObject<AutoFlow.Core.Scripting.Conditions.VisualConditionSpec>(File.ReadAllText(resourcePath))!.Name);
            Assert.True(File.Exists(scriptPath));
        }
        finally
        {
            File.Delete(scriptPath);
            if (Directory.Exists(gameRoot)) Directory.Delete(gameRoot, true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void RelatedActionLayoutShowsOnlyFilteredItemsAndClearCommand() => OnUi(async () =>
    {
        var window = new MainWindow();
        using var vm = (MainViewModel)window.DataContext;
        var layout = (FrameworkElement)window.Content;
        window.Content = null; layout.DataContext = vm;
        OpenDaily(vm);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillActionsCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        layout.Measure(new Size(1320, 820)); layout.Arrange(new Rect(0, 0, 1320, 820)); layout.UpdateLayout();
        var controls = Descendants(layout).ToList();
        var list = Assert.Single(controls.OfType<ListBox>(), l => ReferenceEquals(l.ItemsSource, vm.VisibleLibraryActionBlocks));
        Assert.Equal(5, list.Items.Count);
        var clear = Assert.Single(controls.OfType<Button>(), b => ReferenceEquals(b.Command, vm.ClearActionResourceFilterCommand));
        Assert.Equal(Visibility.Visible, clear.Visibility);
        Assert.True(clear.IsEnabled);
        Assert.Contains(controls.OfType<TextBlock>(), t => t.Text == "关联资源：登录奖励");
        var snapshotPath = Environment.GetEnvironmentVariable("AUTOFLOW_RELATED_UI_SNAPSHOT_PATH");
        if (!string.IsNullOrEmpty(snapshotPath))
        {
            var bitmap = new RenderTargetBitmap(1320, 820, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(layout);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(snapshotPath); encoder.Save(file);
        }
    });
    [Fact]
    public void DiscardingHiddenEditsBeforeReplacementReloadsSavedResources() => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.No };
        using var vm = new MainViewModel(dialogs); OpenDaily(vm);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillConditionsCommand.Execute(null);
        var original = vm.VisibleLibraryConditions[0].Name;
        vm.VisibleLibraryConditions[0].Name = "Discard this temporary change";
        vm.ClearConditionResourceFilterCommand.Execute(null);
        vm.WorkspaceIndex = 1; vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(1, dialogs.ConfirmCount);
        vm.SelectedStep = vm.Steps[1]; vm.EditSkillConditionsCommand.Execute(null);
        Assert.Equal(original, vm.VisibleLibraryConditions[0].Name);
        return Task.CompletedTask;
    });
    [Fact]
    public void ComposedResourcesShowHomeOnceAndJumpWithoutLosingParentEdits() => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.Cancel };
        using var vm = new MainViewModel(dialogs); OpenDaily(vm);
        vm.SelectedStep = vm.Steps[2]; vm.EditSkillActionsCommand.Execute(null);
        var p = "LastCloudia.DailyCollection.";
        Assert.Equal(new[] { "EnterFriends", "CollectAndSendFriends", "ReturnHome", "AfterBranch", "NoMatch" }.Select(x => p + x), vm.VisibleLibraryActionBlocks.Select(x => x.Id));
        var parent = vm.VisibleLibraryActionBlocks.Single(b => b.Id == p + "CollectAndSendFriends");
        vm.SelectedLibraryActionBlock = parent;
        parent.Steps[0].Action!.PositionX = 222;
        vm.SelectedBlockStep = parent.Steps.Last();
        Assert.True(vm.EditReferencedBlockCommand.CanExecute(null));
        vm.EditReferencedBlockCommand.Execute(null);
        Assert.Equal(p + "ReturnHome", vm.SelectedLibraryActionBlock!.Id);
        Assert.Equal("LastCloudia.DailyCollection.Friends", vm.ActionResourceSkillId);
        Assert.Equal(222, parent.Steps[0].Action!.PositionX);
        vm.SelectedLibraryActionBlock = parent;
        vm.SelectedBlockStep = parent.Steps[0];
        vm.InsertBlockReferences([p + "ReturnHome"]);
        Assert.Equal(6, parent.Steps.Count);
        Assert.Single(vm.VisibleLibraryActionBlocks, b => b.Id == p + "ReturnHome");
        Assert.Throws<ActionBlockResolutionException>(() => vm.InsertBlockReferences([parent.Id]));
        Assert.Equal(6, parent.Steps.Count);
        vm.ClearActionResourceFilterCommand.Execute(null);
        vm.WorkspaceIndex = 1; vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(1, dialogs.ConfirmCount);
        return Task.CompletedTask;
    });
    [Fact]
    public void CompositionLayoutExposesReferenceInsertionAndTargetEditing() => OnUi(async () =>
    {
        var window = new MainWindow(); using var vm = (MainViewModel)window.DataContext;
        var layout = (FrameworkElement)window.Content; window.Content = null; layout.DataContext = vm;
        OpenDaily(vm); vm.SelectedStep = vm.Steps[2]; vm.EditSkillActionsCommand.Execute(null);
        vm.SelectedLibraryActionBlock = vm.VisibleLibraryActionBlocks.Single(b => b.Id.EndsWith(".CollectAndSendFriends"));
        vm.SelectedBlockStep = vm.SelectedLibraryActionBlock.Steps.Last();
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        layout.Measure(new Size(1320, 820)); layout.Arrange(new Rect(0, 0, 1320, 820)); layout.UpdateLayout();
        var controls = Descendants(layout).ToList();
        Assert.True(Assert.Single(controls.OfType<Button>(), b => ReferenceEquals(b.Command, vm.InsertBlockReferenceCommand)).IsEnabled);
        var edit = Assert.Single(controls.OfType<Button>(), b => ReferenceEquals(b.Command, vm.EditReferencedBlockCommand));
        Assert.True(edit.IsEnabled); Assert.Equal(Visibility.Visible, edit.Visibility);
        var snapshot = Environment.GetEnvironmentVariable("AUTOFLOW_COMPOSITION_UI_SNAPSHOT_PATH");
        if (!string.IsNullOrEmpty(snapshot))
        {
            var image = new RenderTargetBitmap(1320, 820, 96, 96, PixelFormats.Pbgra32); image.Render(layout);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(snapshot); encoder.Save(file);
        }
    });
    private sealed class ResourceSkill : AutoFlow.Core.Skills.ISkill
    {
        public string Name { get; } = "RelatedTest." + Guid.NewGuid().ToString("N");
        public string Description => "通用资源测试";
        public IReadOnlyList<AutoFlow.Core.Skills.SkillResourceReference> SharedResources { get; init; } = [];
        public IReadOnlyList<AutoFlow.Core.Skills.SkillConditionReference> SharedConditions { get; init; } = [];
        public IReadOnlyList<AutoFlow.Core.Skills.SkillActionReference> SharedActions { get; init; } = [];
        public Task ExecuteAsync(ScriptExecutionContext context, Dictionary<string, object>? parameters, CancellationToken ct) => Task.CompletedTask;
    }
    private static void SelectResourceSkill(MainViewModel vm, ResourceSkill skill)
    {
        AutoFlow.Core.Skills.SkillRegistry.Instance.Register(skill);
        var step = StepViewModel.ForAction(new Instruction { CommandType = CommandType.CallSkill, SkillName = skill.Name });
        vm.Steps.Add(step); vm.SelectedStep = step;
    }

    [Fact]
    public void EmptyAndMissingDependenciesStayScopedAndDoNotExposeUnrelatedResources() => OnUi(() =>
    {
        using var vm = new MainViewModel(new Dialogs());
        SelectResourceSkill(vm, new ResourceSkill());
        vm.EditSkillConditionsCommand.Execute(null);
        Assert.True(vm.IsConditionResourceFiltered); Assert.Empty(vm.VisibleLibraryConditions);
        Assert.Contains("未声明", vm.ConditionResourceMessage);
        vm.EditSkillActionsCommand.Execute(null);
        Assert.True(vm.IsActionResourceFiltered); Assert.Empty(vm.VisibleLibraryActionBlocks);
        Assert.Contains("未声明", vm.ActionResourceMessage);
        SelectResourceSkill(vm, new ResourceSkill
        {
            SharedResources = [new("LastCloudia.Home", "Missing.Action"), new("lastcloudia.home", "Missing.Action")],
            SharedConditions = [new("Missing.Condition")]
        });
        vm.EditSkillConditionsCommand.Execute(null);
        Assert.Equal("LastCloudia.Home", Assert.Single(vm.VisibleLibraryConditions).Id);
        Assert.Contains("Missing.Condition", vm.ConditionResourceMessage);
        vm.EditSkillActionsCommand.Execute(null);
        Assert.Empty(vm.VisibleLibraryActionBlocks);
        Assert.Contains("Missing.Action", vm.ActionResourceMessage);
        Assert.Null(vm.SelectedLibraryActionBlock);
        return Task.CompletedTask;
    });

    [Fact]
    public void ResourceOrderUsesDeclaredRolesRatherThanNamesOrDailySkillIds() => OnUi(() =>
    {
        using var vm = new MainViewModel(new Dialogs());
        foreach (var id in new[] { "Z", "A", "B" }) vm.LibraryActionBlocks.Add(new ActionBlockViewModel(new ActionBlock { Id = id }));
        SelectResourceSkill(vm, new ResourceSkill
        {
            SharedActions = [new("A", AutoFlow.Core.Skills.SkillActionRole.Wait), new("Z", AutoFlow.Core.Skills.SkillActionRole.Entry), new("B")]
        });
        vm.EditSkillActionsCommand.Execute(null);
        Assert.Equal(new[] { "Z", "B", "A" }, vm.VisibleLibraryActionBlocks.Select(b => b.Id));
        var selected = vm.SelectedLibraryActionBlock!;
        vm.LibraryActionBlocks.Remove(selected);
        Assert.Equal(new[] { "B", "A" }, vm.VisibleLibraryActionBlocks.Select(b => b.Id));
        Assert.Contains("Z", vm.ActionResourceMessage);
        Assert.Equal("B", vm.SelectedLibraryActionBlock!.Id);
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrowsingSkillResourcesDoesNotPromptToSave(bool conditions) => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.Cancel };
        using var vm = new MainViewModel(dialogs);
        vm.WorkspaceIndex = 1;
        vm.LastCloudia.SelectedModule = Assert.Single(vm.LastCloudia.Modules, m => m.Id == "LastCloudia.DailyCollection");
        vm.OpenGameInEditorCommand.Execute(null);
        vm.SelectedStep = vm.Steps[1];
        if (conditions) vm.EditSkillConditionsCommand.Execute(null);
        else vm.EditSkillActionsCommand.Execute(null);
        vm.WorkspaceIndex = 1;
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(0, dialogs.ConfirmCount);
        Assert.Equal(0, vm.WorkspaceIndex);
        Assert.Equal(7, vm.Steps.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public void BrowsingAnotherSkillKeepsActualResourceEditsProtected() => OnUi(() =>
    {
        var dialogs = new Dialogs { Answer = MessageBoxResult.Cancel };
        using var vm = new MainViewModel(dialogs);
        vm.WorkspaceIndex = 1;
        vm.LastCloudia.SelectedModule = Assert.Single(vm.LastCloudia.Modules, m => m.Id == "LastCloudia.DailyCollection");
        vm.OpenGameInEditorCommand.Execute(null);
        vm.SelectedStep = vm.Steps[1];
        vm.EditSkillConditionsCommand.Execute(null);
        var edited = vm.VisibleLibraryConditions.Single(c => c.Id == "LastCloudia.DailyCollection.LoginOk1");
        edited.Name += "（尚未保存的修改）";
        vm.SelectedStep = vm.Steps[2];
        vm.EditSkillConditionsCommand.Execute(null);
        vm.WorkspaceIndex = 1;
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.Equal(1, vm.WorkspaceIndex);
        Assert.Contains("尚未保存的修改", edited.Name);
        return Task.CompletedTask;
    });
    [Fact]
    public void NavigationLoadsCompletePresetWithoutChangingEditorAndCopiesKeepMetadata() => OnUi(() =>
    {
        var dialogs = new Dialogs();
        using var vm = new MainViewModel(dialogs);
        vm.SelectedGame = "OtherGame";
        var size = (vm.ResizeWidth, vm.ResizeHeight, vm.ScriptReferenceWidth, vm.ScriptReferenceHeight);
        vm.WorkspaceIndex = 1;
        Assert.Contains("已加载", vm.GameLoadStatus);
        Assert.Equal(3, vm.LastCloudia.Modules.Count);
        Assert.Equal("LastCloudia.MultiPlayerGame", vm.LastCloudia.SelectedModule!.Id);
        Assert.Equal(size, (vm.ResizeWidth, vm.ResizeHeight, vm.ScriptReferenceWidth, vm.ScriptReferenceHeight));
        Assert.False(vm.IsCapturing);
        Assert.False(vm.IsRunning);
        Assert.Empty(vm.Rules);
        Assert.Equal("OtherGame", vm.SelectedGame);
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(0, vm.WorkspaceIndex);
        Assert.Equal(5, vm.Rules.Count);
        var presetPath = System.IO.Path.Combine(AppContext.BaseDirectory, "RuleTemplates", "LastCloudia", "Rules", "MultiPlayerGame.rules.json");
        Assert.Equal(presetPath, vm.LastCloudia.SelectedModule.ScriptPath);
        var entry = Assert.Single(new TemplateIndex().Build("LastCloudia", TemplateKind.Rule, out _),
            entry => string.Equals(entry.FilePath, presetPath, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(5, entry.ItemCount);
        var expected = GameTaskScript.Load(presetPath);
        var snapshot = vm.BuildRuleDocument();
        Assert.Equal(expected.IdleTickMs, snapshot.IdleTickMs);
        Assert.Equal(expected.Metadata.Description, snapshot.Metadata.Description);
        Assert.Equal(expected.Rules.Select(r => r.Name), snapshot.Rules.Select(r => r.Name));
        Assert.Equal(JsonConvert.SerializeObject(expected), JsonConvert.SerializeObject(snapshot));
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(0, dialogs.ConfirmCount);
        Assert.NotNull(vm.Rules[0].Actions[0].Block);
        var copyPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AutoFlow-copy-" + Guid.NewGuid().ToString("N") + ".rules.json");
        try
        {
            new RuleScriptService().Save(snapshot, copyPath);
            var libraries = vm.LastCloudia.LoadLibraries();
            GameTaskScript.Validate(GameTaskScript.Load(copyPath), libraries.Conditions, libraries.Blocks, AppContext.BaseDirectory);
        }
        finally { File.Delete(copyPath); }
        vm.Rules[0].Enabled = false;
        vm.WorkspaceIndex = 1;
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(1, dialogs.ConfirmCount);
        Assert.True(vm.Rules[0].Enabled);
        return Task.CompletedTask;
    });

    [Fact]
    public void DailyCollectionIsEditableWhileUnconfiguredAndOpensItsActualResources() => OnUi(() =>
    {
        using var vm = new MainViewModel(new Dialogs());
        vm.WorkspaceIndex = 1;
        var module = Assert.Single(vm.LastCloudia.Modules, m => m.Id == "LastCloudia.DailyCollection");
        vm.LastCloudia.SelectedModule = module;
        Assert.True(module.IsEditable);
        Assert.False(module.IsRunnable);
        Assert.False(vm.LastCloudia.CanRunSelectedModule);
        Assert.True(vm.OpenGameInEditorCommand.CanExecute(null));
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(7, vm.Steps.Count);
        vm.SelectedStep = vm.Steps[1];
        Assert.True(vm.EditSkillConditionsCommand.CanExecute(null));
        vm.EditSkillConditionsCommand.Execute(null);
        Assert.Equal(MainViewModel.ConditionTabIndex, vm.SelectedTabIndex);
        Assert.Contains(vm.VisibleLibraryConditions, c => c.Id == "LastCloudia.DailyCollection.LoginOk1");
        Assert.Contains(vm.VisibleLibraryConditions, c => c.Id == "LastCloudia.Home");
        Assert.False(vm.VisibleLibraryConditions.Single(c => c.Id == "LastCloudia.DailyCollection.LoginOk1").IsConfigured);
        vm.SelectedTabIndex = MainViewModel.LinearTabIndex;
        vm.EditSkillActionsCommand.Execute(null);
        Assert.Equal(MainViewModel.ActionBlockTabIndex, vm.SelectedTabIndex);
        Assert.Contains(vm.VisibleLibraryActionBlocks, b => b.Id == "LastCloudia.DailyCollection.EnterLoginReward");
        Assert.NotNull(vm.SelectedLibraryActionBlock);
        Assert.False(vm.IsCapturing);
        Assert.False(vm.IsRunning);
        return Task.CompletedTask;
    });
    [Fact]
    public void WeekRoundCountIsCopiedIntoEachRunSnapshot() => OnUi(() =>
    {
        using var vm = new MainViewModel(new Dialogs());
        vm.WorkspaceIndex = 1;
        vm.LastCloudia.SelectedModule = Assert.Single(vm.LastCloudia.Modules, m => m.Id == "LastCloudia.WeekRound");
        Assert.Equal("4", vm.LastCloudia.WeekRoundCountText);
        vm.LastCloudia.WeekRoundCountText = "";
        Assert.False(vm.LastCloudia.CanRunSelectedModule);
        Assert.Throws<InvalidOperationException>(() => vm.LastCloudia.CreateRunSnapshot());

        vm.LastCloudia.WeekRoundCountText = "1";
        var first = vm.LastCloudia.CreateRunSnapshot().LinearScript!;
        vm.LastCloudia.WeekRoundCountText = "20";
        var second = vm.LastCloudia.CreateRunSnapshot().LinearScript!;
        var expander = new ScriptStepExpander();
        Assert.Equal(1, Assert.Single(expander.Expand(first, "test")).Instruction.SkillParameters!["rounds"]);
        Assert.Equal(20, Assert.Single(expander.Expand(second, "test")).Instruction.SkillParameters!["rounds"]);
        Assert.Null(Assert.Single(expander.Expand(vm.LastCloudia.SelectedModule!.LinearScript!, "test")).Instruction.SkillParameters);
        return Task.CompletedTask;
    });

    [Fact]
    public void WeekRoundModuleOpensOneCallSkillInLinearEditor() => OnUi(() =>
    {
        using var vm = new MainViewModel(new Dialogs());
        vm.WorkspaceIndex = 1;
        var weekRound = Assert.Single(vm.LastCloudia.Modules, m => m.Id == "LastCloudia.WeekRound");
        Assert.True(weekRound.IsRunnable);
        vm.LastCloudia.SelectedModule = weekRound;
        Assert.Contains("已加载", vm.GameLoadStatus);

        vm.OpenGameInEditorCommand.Execute(null);

        Assert.Equal(0, vm.WorkspaceIndex);
        Assert.Equal(MainViewModel.LinearTabIndex, vm.SelectedTabIndex);
        var step = Assert.Single(vm.Steps);
        Assert.Equal(CommandType.CallSkill, step.Action!.CommandType);
        Assert.Equal("LastCloudia.WeekRound", step.Model!.SkillName);
        Assert.Empty(vm.Rules);
        Assert.Equal(750, vm.ResizeWidth);
        Assert.Equal(1040, vm.ResizeHeight);
        return Task.CompletedTask;
    });

    [Fact]
    public void ModuleSelectionIsLockedForTheWholeRun() => OnUi(async () =>
    {
        using var vm = new MainViewModel(new Dialogs());
        vm.WorkspaceIndex = 1;
        var multi = vm.LastCloudia.SelectedModule!;
        var weekRound = Assert.Single(vm.LastCloudia.Modules, m => m.Id == "LastCloudia.WeekRound");

        vm.RunScriptCommand.Execute(null);
        Assert.True(vm.IsRunning);
        Assert.True(vm.LastCloudia.SelectionLocked);
        vm.LastCloudia.SelectedModule = weekRound;
        Assert.Same(multi, vm.LastCloudia.SelectedModule);

        vm.StopScriptCommand.Execute(null);
        await vm.CurrentRun;
        Assert.False(vm.LastCloudia.SelectionLocked);
        vm.LastCloudia.SelectedModule = weekRound;
        Assert.Same(weekRound, vm.LastCloudia.SelectedModule);
    });

    [Theory]
    [InlineData("multi_clear_reward", "MultiClearReward")]
    [InlineData("unable_to_join", "UnableToJoin")]
    [InlineData("multi_game_refight", "MultiGameRefight")]
    [InlineData("first_clear_reward", "FirstClearReward")]
    [InlineData("first_meeting", "FirstMeeting")]
    [InlineData("refight_denied", "RefightDenied")]
    [InlineData("abandon_task", "AbandonTask")]
    [InlineData("server_connection_fail_retreat", "ServerConnectionFailRetreat")]
    [InlineData("server_connection_fail_return", "ServerConnectionFailReturn")]
    [InlineData("server_connection_fail_multiplayer", "ServerConnectionFailMultiplayer")]
    [InlineData("network_error", "NetworkError")]
    public void SharedActionReferenceSurvivesEditorAndSave(string file, string suffix) => OnUi(() =>
    {
        var source = Path.Combine(AppContext.BaseDirectory, "RuleTemplates", "LastCloudia", "Rules", file + ".rules.json");
        var service = new RuleScriptService();
        var rule = Assert.Single(service.Load(source).Rules);
        var editor = new RuleViewModel(rule);
        Assert.Null(Assert.Single(editor.Actions).Model); // a reference, not a copied Click
        editor.SyncActions();
        var path = Path.Combine(Path.GetTempPath(), "AutoFlow-reward-" + Guid.NewGuid().ToString("N") + ".rules.json");
        try
        {
            service.Save(new RuleScript { Rules = [editor.Model] }, path);
            var saved = Assert.Single(service.Load(path).Rules);
            Assert.Empty(saved.Actions);
            Assert.Equal("LastCloudia." + suffix, saved.ConditionRef);
            Assert.Equal("LastCloudia.Confirm" + suffix, Assert.Single(saved.Steps).BlockRef!.BlockId);
        }
        finally { File.Delete(path); }
        return Task.CompletedTask;
    });

    [Fact]
    public void ActionBlockClickCoordinatesCanBePickedFromPreview() => OnUi(() =>
    {
        using var vm = new MainViewModel(new Dialogs());
        var block = new ActionBlock
        {
            Id = "Test.Click",
            Steps =
            [
                new ActionSpec
                {
                    Type = CommandType.Click,
                    Parameters = new()
                    {
                        [nameof(Instruction.PositionX)] = 10,
                        [nameof(Instruction.PositionY)] = 20
                    }
                }
            ]
        };

        vm.SelectedTabIndex = MainViewModel.ActionBlockTabIndex;
        vm.SelectedLibraryActionBlock = new ActionBlockViewModel(block);
        vm.ScriptReferenceWidth = 750;
        vm.ScriptReferenceHeight = 1040;
        vm.IsPickingCoordinate = true;

        vm.OnPreviewClicked(0.5, 0.25);

        Assert.Equal(375, vm.SelectedBlockAction!.PositionX);
        Assert.Equal(260, vm.SelectedBlockAction.PositionY);
        Assert.False(vm.IsPickingCoordinate);

        vm.SelectedLibraryActionBlock.ApplyToModel();
        var saved = ActionSpecMapper.ToInstruction(Assert.Single(block.Steps));
        Assert.Equal(375, saved.PositionX);
        Assert.Equal(260, saved.PositionY);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveCancellationOrFailureDoesNotReplaceDocument(bool fail) => OnUi(() =>
    {
        var dialogs = new Dialogs();
        using var vm = new MainViewModel(dialogs);
        vm.WorkspaceIndex = 1;
        vm.OpenGameInEditorCommand.Execute(null);
        vm.Rules[0].Name = "unsaved marker";
        vm.WorkspaceIndex = 1;
        dialogs.Answer = MessageBoxResult.Yes;
        dialogs.Path = fail ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing", "copy.json") : null;
        vm.OpenGameInEditorCommand.Execute(null);
        Assert.Equal(1, vm.WorkspaceIndex);
        Assert.Equal("unsaved marker", vm.Rules[0].Name);
        Assert.Equal(fail, dialogs.Error is not null);
        return Task.CompletedTask;
    });

    [Fact]
    public void StartupLocksEnvironmentAndCanCancelBeforeWindowOrCaptureOperations() => OnUi(async () =>
    {
        using var vm = new MainViewModel(new Dialogs());
        vm.RunScriptCommand.Execute(null);
        var run = vm.CurrentRun;
        Assert.True(vm.IsRunning);
        Assert.False(vm.CanChangeEnvironment);
        Assert.True(vm.StopScriptCommand.CanExecute(null));
        Assert.False(vm.StartCaptureCommand.CanExecute(null));
        Assert.False(vm.StopCaptureCommand.CanExecute(null));
        vm.RunScriptCommand.Execute(null);
        Assert.Same(run, vm.CurrentRun);
        vm.WorkspaceIndex = 1;
        Assert.True(vm.IsRunning);
        vm.StopScriptCommand.Execute(null);
        await run;
        Assert.False(vm.IsRunning);
        Assert.True(vm.CanChangeEnvironment);
        Assert.False(vm.IsCapturing);
        Assert.Contains("已停止", vm.TaskStatus);
        vm.RunScriptCommand.Execute(null);
        vm.StopScriptCommand.Execute(null);
        await vm.CurrentRun;
        Assert.False(vm.IsRunning);
    });

    [Fact]
    public void GameLayoutBindsSharedControlsAndKeepsStopAvailableDuringStartup() => OnUi(async () =>
    {
        var window = new MainWindow();
        using var vm = (MainViewModel)window.DataContext;
        var layout = (FrameworkElement)window.Content;
        window.Content = null;
        layout.DataContext = vm;
        vm.WorkspaceIndex = 1;
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        layout.Measure(new Size(1320, 820));
        layout.Arrange(new Rect(0, 0, 1320, 820));
        layout.UpdateLayout();
        var controls = Descendants(layout).ToList();
        Assert.Equal(Visibility.Visible, Assert.Single(controls.OfType<LastCloudiaView>()).Visibility);
        var start = Assert.Single(controls.OfType<Button>(), b => Equals(b.Content, "▶ 开始 (F9)"));
        var stop = Assert.Single(controls.OfType<Button>(), b => Equals(b.Content, "■ 停止任务 (F10)"));
        Assert.Same(vm.RunScriptCommand, start.Command);
        Assert.Same(vm.StopScriptCommand, stop.Command);
        Assert.False(start.IsEnabled); // no target window selected
        var snapshotPath = Environment.GetEnvironmentVariable("AUTOFLOW_UI_SNAPSHOT_PATH");
        if (!string.IsNullOrEmpty(snapshotPath))
        {
            var bitmap = new RenderTargetBitmap(1320, 820, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(layout);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(snapshotPath)!);
            using var stream = File.Create(snapshotPath);
            encoder.Save(stream);
        }
        vm.RunScriptCommand.Execute(null);
        Assert.True(stop.Command.CanExecute(null));
        Assert.All(controls.OfType<ComboBox>().Where(c => c.IsVisible), c => Assert.False(c.IsEnabled));
        vm.StopScriptCommand.Execute(null);
        await vm.CurrentRun;
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
