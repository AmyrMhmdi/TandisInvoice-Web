using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Dialogs;

// Native caption controls retain Windows ordering. Each dialog's content is Persian RTL.
public class DialogWindow : Window
{
    public DialogWindow()
    {
        ToastService.Initialize();
        Controls.FormKeyboard.Install(this, escapeCloses: true);
        Controls.WheelScrolling.Install(this);
        FlowDirection = FlowDirection.LeftToRight;
        FontFamily = Controls.AppTypography.Family; FontSize = Controls.AppTypography.BodySize;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage("fa-IR");
        Background = new SolidColorBrush(Color.FromRgb(243, 245, 247));
        Foreground = new SolidColorBrush(Color.FromRgb(37, 50, 71));
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/TandisInvoice.App;component/Styles.xaml", UriKind.Relative) });
        Width = 820; Height = 680; MinWidth = 540; MinHeight = 360;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, area.Width); MinHeight = Math.Min(MinHeight, area.Height);
            MaxWidth = area.Width; MaxHeight = area.Height;
            Width = Math.Min(Width, area.Width); Height = Math.Min(Height, area.Height);
            Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
            Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
        };
    }

    public bool? Open(Window? owner)
    {
        if (owner is { IsVisible: true }) Owner = owner;
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return ShowDialog();
    }

    internal static Window? ActiveOwner => Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive);
}

public sealed class MasterEditorDialog<T> : DialogWindow where T : class, new()
{
    private readonly MasterListViewModel<T> _model;
    private bool _closing;
    public MasterEditorDialog(string title, UserControl editor, MasterListViewModel<T> model)
    {
        Title = title; Content = editor; DataContext = model; _model = model;
        model.PropertyChanged += ModelChanged;
        Closed += (_, _) => model.PropertyChanged -= ModelChanged;
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_closing && IsVisible && !_model.IsBusy && !_model.IsEditing) DialogResult = _model.LastEditSaved;
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_model.IsBusy) e.Cancel = true;
        else { _closing = true; if (_model.IsEditing) _model.CancelCommand.Execute(null); }
        base.OnClosing(e);
    }
}
