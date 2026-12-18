using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using TandisInvoice.App;

namespace TandisInvoice.Tests;

public sealed class NotificationToastTests
{
    [Fact]
    public void ToastUsesSolidSeverityColorsRtlLayoutAndSurvivesOwnerDeactivation()
        => WpfTest.Run(async () =>
        {
            var styles = (ResourceDictionary)Application.LoadComponent(
                new Uri("/TandisInvoice.App;component/Styles.xaml", UriKind.Relative));
            var owner = new Window { Width = 900, Height = 500, Opacity = 0, ShowInTaskbar = false };
            owner.Resources.MergedDictionaries.Add(styles);
            var toastType = typeof(Notification).Assembly.GetType("TandisInvoice.App.ToastService+Toast")!;
            var toast = Activator.CreateInstance(toastType, BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, args: [owner], culture: null)!;
            var card = (Border)GetField(toastType, "_card").GetValue(toast)!;
            var popup = (Popup)GetField(toastType, "_popup").GetValue(toast)!;
            var text = (TextBlock)GetField(toastType, "_text").GetValue(toast)!;
            var timer = (DispatcherTimer)GetField(toastType, "_timer").GetValue(toast)!;

            try
            {
                owner.Show();
                Show(toastType, toast, new Notification("پیام موفق کوتاه", NotificationSeverity.Success));
                Assert.Equal(Color.FromRgb(0x14, 0x60, 0x3A), ((SolidColorBrush)card.Background).Color);
                Assert.Equal(Brushes.White, text.Foreground);
                Assert.Equal(FlowDirection.RightToLeft, text.FlowDirection);
                Assert.Equal("fa-ir", text.Language.IetfLanguageTag);
                Assert.Equal(TextAlignment.Right, text.TextAlignment);
                Assert.Equal(TandisInvoice.App.Controls.AppTypography.Family, text.FontFamily);
                Assert.Equal(TimeSpan.FromSeconds(3), timer.Interval);
                Assert.True(popup.IsOpen);
                Assert.InRange(popup.HorizontalOffset,
                    owner.ActualWidth - card.DesiredSize.Width - 24 - 0.1,
                    owner.ActualWidth - card.DesiredSize.Width - 24 + 0.1);

                var layout = Assert.IsType<Grid>(card.Child);
                Assert.Equal(FlowDirection.RightToLeft, layout.FlowDirection);
                var close = Assert.IsType<Button>(layout.Children[0]);
                Assert.Equal(0, Grid.GetColumn(close));
                Assert.Equal(HorizontalAlignment.Center, close.HorizontalAlignment);
                Assert.Equal(VerticalAlignment.Top, close.VerticalAlignment);

                var longMessage = string.Join(' ', Enumerable.Repeat("هشدار طولانی برای آزمون شکستن متن فارسی و حفظ اندازه‌گیری کارت", 8));
                Show(toastType, toast, new Notification(longMessage, NotificationSeverity.Warning));
                Assert.Equal(Color.FromRgb(0x92, 0x5F, 0x00), ((SolidColorBrush)card.Background).Color);
                Assert.Equal(Brushes.White, close.Foreground);
                Assert.Equal(TimeSpan.FromSeconds(7), timer.Interval);
                Assert.Contains("هشدار طولانی", text.Text);
                Assert.True(card.DesiredSize.Width <= owner.ActualWidth - 24);
                Assert.True(card.DesiredSize.Height > 54, "Long Persian text should wrap instead of clipping.");

                Show(toastType, toast, new Notification("خطا", NotificationSeverity.Error));
                Assert.Equal(Color.FromRgb(0xAC, 0x24, 0x24), ((SolidColorBrush)card.Background).Color);
                Assert.Equal(TimeSpan.FromSeconds(10), timer.Interval);
                Assert.Equal("خطا", text.Text); // A new notification deterministically replaces the current one.

                var otherWindow = new Window { Width = 300, Height = 200, Opacity = 0, ShowInTaskbar = false };
                try
                {
                    otherWindow.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(popup.IsOpen); // Deactivation does not dismiss the active toast.
                    close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(popup.IsOpen); // Manual close remains available.
                }
                finally { otherWindow.Close(); }
            }
            finally { owner.Close(); }
        });

    private static FieldInfo GetField(Type type, string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static void Show(Type type, object toast, Notification notification) =>
        type.GetMethod("Show", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(toast, [notification]);
}
