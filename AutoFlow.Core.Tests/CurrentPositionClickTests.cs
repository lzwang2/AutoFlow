using AutoFlow.Core.Input;
using AutoFlow.Core.Scripting;
using AutoFlow.Core.Scripting.Handlers;
using AutoFlow.Core.Scripting.Instructions;
using Fischless.WindowsInput;
using System.Reflection;
using Xunit;

namespace AutoFlow.Core.Tests;

public sealed class CurrentPositionClickTests
{
    public class MouseProxy : DispatchProxy
    {
        public Action? Clicked;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "LeftButtonClick") Clicked?.Invoke();
            else throw new InvalidOperationException("Current-position clicks must not move or transform the pointer: " + targetMethod.Name);
            return this;
        }
    }
    private sealed class Input(IMouseSimulator mouse) : IInputSimulator
    {
        public IMouseSimulator Mouse => mouse;
        public IKeyboardSimulator Keyboard => throw new NotSupportedException();
        public IInputDeviceStateAdaptor InputDeviceState => throw new NotSupportedException();
    }
    private static ScriptExecutionContext Context(IMouseSimulator mouse) => new()
    {
        Capture = null!, Input = new InputService(new Input(mouse)), CoordinateTransform = null!, WindowInfo = null!, TemplateMatch = null!
    };

    [Fact]
    public async Task CurrentPositionClickUsesConfiguredCountWithoutMovingMouse()
    {
        var mouse = DispatchProxy.Create<IMouseSimulator, MouseProxy>();
        var clicks = 0; ((MouseProxy)mouse).Clicked = () => clicks++;
        await new ClickHandler().ExecuteAsync(new Instruction
        { UseCurrentMousePosition = true, ClickCount = 5, ClickIntervalMs = 1 }, Context(mouse), default);
        Assert.Equal(5, clicks);
    }

    [Fact]
    public async Task CancellationInterruptsCurrentPositionClickGroup()
    {
        using var cts = new CancellationTokenSource();
        var mouse = DispatchProxy.Create<IMouseSimulator, MouseProxy>();
        var clicks = 0; ((MouseProxy)mouse).Clicked = () => { clicks++; if (clicks == 2) cts.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ClickHandler().ExecuteAsync(new Instruction
        { UseCurrentMousePosition = true, ClickCount = 5, ClickIntervalMs = 300 }, Context(mouse), cts.Token));
        Assert.Equal(2, clicks);
    }
}
