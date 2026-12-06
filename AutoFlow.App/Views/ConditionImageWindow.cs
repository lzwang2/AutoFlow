using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutoFlow.Core.Scripting.Conditions;

namespace AutoFlow.App.Views;

/// <summary>Read-only view of the exact image used by a shared condition.</summary>
public sealed class ConditionImageWindow : Window
{
    public ConditionImageWindow(VisualConditionSpec condition, string imagePath)
    {
        // OnLoad and a stream avoid URI caching and release the file before showing the window.
        var bitmap = new BitmapImage();
        using (var stream = File.OpenRead(imagePath))
        {
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
        }
        bitmap.Freeze();

        Title = $"原始截图 — {condition.Name}";
        Width = 900;
        Height = 650;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(12) };
        var details = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(details, Dock.Top);
        root.Children.Add(details);
        details.Children.Add(new TextBlock
        {
            Text = $"{condition.Name} ({condition.Id})",
            FontWeight = FontWeights.Bold
        });
        details.Children.Add(new TextBox
        {
            Text = imagePath, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Margin = new Thickness(0, 5, 0, 5)
        });
        var region = condition.HasRegion
            ? $"({condition.RegionX1}, {condition.RegionY1}) – ({condition.RegionX2}, {condition.RegionY2})"
            : "全画面";
        details.Children.Add(new TextBlock
        {
            Text = $"图片：{bitmap.PixelWidth} × {bitmap.PixelHeight} 像素    判定区域：{region}\n" +
                   $"参考窗口：{condition.ReferenceOuterWidth} × {condition.ReferenceOuterHeight}",
            TextWrapping = TextWrapping.Wrap
        });

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0)
        };
        details.Children.Add(controls);
        var zoom = new Slider
        {
            Minimum = 25, Maximum = 800, Value = 100, Width = 240,
            SmallChange = 25, LargeChange = 100, VerticalAlignment = VerticalAlignment.Center
        };
        var percentage = new TextBlock
        {
            Text = "100%", Width = 60, Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var original = new Button { Content = "100% 原始大小", Padding = new Thickness(8, 3, 8, 3) };
        controls.Children.Add(zoom);
        controls.Children.Add(percentage);
        controls.Children.Add(original);

        var picture = new Image
        {
            Source = bitmap, Stretch = Stretch.Fill,
            Width = bitmap.PixelWidth, Height = bitmap.PixelHeight,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
        root.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.DimGray, Content = picture
        });
        zoom.ValueChanged += (_, _) =>
        {
            picture.Width = bitmap.PixelWidth * zoom.Value / 100;
            picture.Height = bitmap.PixelHeight * zoom.Value / 100;
            percentage.Text = $"{zoom.Value:F0}%";
        };
        original.Click += (_, _) => zoom.Value = 100;
        Content = root;
    }
}
