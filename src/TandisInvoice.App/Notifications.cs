using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Threading;

namespace TandisInvoice.App;

public enum NotificationSeverity { Success, Warning, Error }
public sealed record Notification(string Text, NotificationSeverity Severity)
{
    public string Color => Severity switch { NotificationSeverity.Success => "#14603A", NotificationSeverity.Warning => "#925F00", _ => "#AC2424" };
    public TimeSpan Duration => TimeSpan.FromSeconds(Severity == NotificationSeverity.Success ? 3 : Severity == NotificationSeverity.Warning ? 7 : 10);
}

public static class NotificationCenter
{
    public static event Action<Notification>? Raised;
    public static void Publish(string text, NotificationSeverity severity)
    {
        if (!string.IsNullOrWhiteSpace(text)) Raised?.Invoke(new(text, severity));
    }
}

// One replaceable, non-modal popup per owner. It never moves focus or takes form layout space.
internal static class ToastService
{
    private static bool _initialized;
    private static readonly ConditionalWeakTable<Window, Toast> Toasts = new();
    internal static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        NotificationCenter.Raised += notification =>
        {
            var application = Application.Current;
            if (application is null) return;
            application.Dispatcher.InvokeAsync(() =>
            {
                var owner = application.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? application.MainWindow;
                if (owner is { IsVisible: true }) Toasts.GetValue(owner, window => new Toast(window)).Show(notification);
            });
        };
    }

    private sealed class Toast
    {
        private readonly Popup _popup;
        private readonly Border _card;
        private readonly TextBlock _text;
        private readonly DispatcherTimer _timer;
        private readonly Window _owner;
        internal Toast(Window owner)
        {
            _owner = owner;
            var white = Brushes.White;
            _text = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 24, Foreground = white, FontSize = Controls.AppTypography.BodySize,
                FontFamily = Controls.AppTypography.Family, FlowDirection=FlowDirection.RightToLeft, Language=XmlLanguage.GetLanguage("fa-IR"),
                TextAlignment=TextAlignment.Right, MaxWidth = 390 };
            var close = new Button { Content = "×", Focusable = false, Width = 30, MinHeight = 28, Padding = new Thickness(0),
                Background = Brushes.Transparent, Foreground = white, BorderThickness = new Thickness(0), Margin = new Thickness(12,0,0,0),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, ToolTip = "بستن پیام" };
            close.Style = (Style)owner.FindResource("ToastCloseButton");
            var layout = new Grid { FlowDirection = FlowDirection.RightToLeft };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(close, 0); Grid.SetColumn(_text, 1);
            layout.Children.Add(close); layout.Children.Add(_text);
            _card = new Border { Child = layout, Background=white,BorderThickness=new Thickness(1,1,4,1),Padding = new Thickness(14), CornerRadius = new CornerRadius(4), MaxWidth = 480 };
            _popup = new Popup { Child = _card, AllowsTransparency = true, StaysOpen = true, Focusable = false,
                Placement = PlacementMode.Relative, PlacementTarget = owner, VerticalOffset = 44 };
            _timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher);
            _timer.Tick += (_, _) => Hide(); close.Click += (_, _) => Hide();
            _card.MouseEnter+=(_,_)=>_timer.Stop();_card.MouseLeave+=(_,_)=> {if(_popup.IsOpen)_timer.Start();};
            owner.Closed += (_, _) => Hide();
            owner.LocationChanged += (_, _) => Position(); owner.SizeChanged += (_, _) => Position();
        }
        internal void Show(Notification notification)
        {
            _timer.Stop(); _text.Text = notification.Text;
            var severityBrush = (Brush)new BrushConverter().ConvertFromString(notification.Color)!;
            _card.Background = severityBrush; _card.BorderBrush = severityBrush;
            _card.MaxWidth = Math.Max(180, Math.Min(480, _owner.ActualWidth - 48));
            _text.MaxWidth = Math.Max(120, _card.MaxWidth - 74);
            Position(); _popup.IsOpen = true; _timer.Interval = notification.Duration; _timer.Start();
        }
        private void Position()
        {
            var maxWidth=Math.Max(180,Math.Min(480,_owner.ActualWidth-48));
            _card.MaxWidth=maxWidth;_text.MaxWidth=Math.Max(120,maxWidth-74);
            _card.Measure(new Size(maxWidth,double.PositiveInfinity));
            _popup.HorizontalOffset=Math.Max(16,_owner.ActualWidth-_card.DesiredSize.Width-24);
        }
        private void Hide() { _timer.Stop(); _popup.IsOpen = false; }
    }
}
