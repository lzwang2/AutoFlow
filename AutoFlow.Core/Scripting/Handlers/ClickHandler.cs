using AutoFlow.Core.Scripting.Instructions;

namespace AutoFlow.Core.Scripting.Handlers;

/// <summary>
/// Handler for Click instruction - clicks at specified position
/// </summary>
public sealed class ClickHandler : InstructionHandlerBase
{
    public override CommandType CommandType => CommandType.Click;

    public override async Task ExecuteAsync(Instruction instruction, ScriptExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (instruction.UseCurrentMousePosition)
        {
            for (var i = 0; i < instruction.ClickCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                context.Input.Click();
                await DelayAsync(instruction.ClickIntervalMs, cancellationToken);
            }
            return;
        }
        var scriptX = (int)Math.Round(instruction.PositionX);
        var scriptY = (int)Math.Round(instruction.PositionY);

        // Transform from the script's reference coordinate space to screen coordinates
        var screenPos = context.ScriptToScreen(scriptX, scriptY);

        context.LogAction($"Click: ({scriptX}, {scriptY}) → screen ({screenPos.X}, {screenPos.Y})");

        for (var i = 0; i < instruction.ClickCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            context.Input.ClickAt(screenPos.X, screenPos.Y);
            await DelayAsync(instruction.ClickIntervalMs > 0 ? instruction.ClickIntervalMs : 50, cancellationToken);
        }
    }
}
