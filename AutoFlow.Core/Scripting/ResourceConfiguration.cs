using AutoFlow.Core.Scripting.Conditions;
using AutoFlow.Core.Scripting.Instructions;
using OpenCvSharp;

namespace AutoFlow.Core.Scripting;

public static class ResourceConfiguration
{
    public static void ValidateCondition(VisualConditionSpec condition)
    {
        if (!condition.IsConfigured)
            throw new InvalidOperationException($"条件待配置：{condition.Name} ({condition.Id})");
        if (string.IsNullOrWhiteSpace(condition.EffectiveTemplatePath) || !File.Exists(condition.EffectiveTemplatePath))
            throw new FileNotFoundException($"条件 {condition.Id} 的图片缺失: {condition.EffectiveTemplatePath}");
        using var image = Cv2.ImRead(condition.EffectiveTemplatePath);
        if (image.Empty()) throw new InvalidOperationException($"条件 {condition.Id} 的图片无法解码。");
        // Daily placeholders must never degrade into whole-frame matching.
        if (condition.Id.StartsWith("LastCloudia.DailyCollection.", StringComparison.Ordinal) && !condition.HasRegion)
            throw new InvalidOperationException($"条件 {condition.Id} 的截图区域尚未配置。");
        if (condition.HasRegion && (condition.ReferenceOuterWidth <= 0 || condition.ReferenceOuterHeight <= 0 ||
            condition.RegionX2 > condition.ReferenceOuterWidth || condition.RegionY2 > condition.ReferenceOuterHeight))
            throw new InvalidOperationException($"条件 {condition.Id} 的区域或参考窗口尺寸无效。");
        if (!double.IsFinite(condition.MatchThreshold) || condition.MatchThreshold is < 0 or > 1 ||
            !double.IsFinite(condition.MeanDiffThreshold) || condition.MeanDiffThreshold < 0)
            throw new InvalidOperationException($"条件 {condition.Id} 的匹配阈值无效。");
    }

    public static void ValidateAction(Instruction action, string origin)
    {
        if (action.IntervalToNextInstructionMs < 0 ||
            action.CommandType == CommandType.WaitTime && action.WaitTimeMilliseconds < 0)
            throw new InvalidOperationException($"{origin} 的等待时间不能为负数。");
        if (action.CommandType == CommandType.Click &&
            (!double.IsFinite(action.PositionX) || !double.IsFinite(action.PositionY) ||
             action.PositionX < 0 || action.PositionY < 0 || action.ClickCount <= 0 || action.ClickIntervalMs < 0))
            throw new InvalidOperationException($"{origin} 的点击参数无效。");
    }
}
