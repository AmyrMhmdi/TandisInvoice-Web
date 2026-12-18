using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TandisInvoice.Core;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Views;

public partial class HistoricalSummaryView : UserControl
{
    private readonly HistoricalSummaryViewModel _model;
    private int _filterColumn;
    private Button? _filterButton;
    public HistoricalSummaryView(HistoricalSummaryViewModel model)
    {
        InitializeComponent(); DataContext=_model=model;
        model.PropertyChanged+=ModelChanged;
        Loaded+=(_,_)=> {model.PropertyChanged-=ModelChanged;model.PropertyChanged+=ModelChanged;};
        Unloaded+=(_,_)=> {model.PropertyChanged-=ModelChanged;ColumnFilterPopup.IsOpen=false;};
        ModelChanged(this,new(nameof(HistoricalSummaryViewModel.Preview)));
    }
    public void RestoreSortIndicators()
    {
        foreach(var column in SummaryGrid.Columns)
        {
            var sorts=_model.Rows.SortDescriptions.Where(s=>s.PropertyName==column.SortMemberPath).ToArray();
            column.SortDirection=sorts.Length>0 ? sorts[0].Direction : null;
        }
    }
    private void Summary_DoubleClick(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left || e.OriginalSource is not DependencyObject source)return;
        if(ItemsControl.ContainerFromElement(SummaryGrid,source) is not DataGridRow {Item:HistoricalSummaryRow row})return;
        if(_model.OpenRecordCommand.CanExecute(row)) {_model.OpenRecordCommand.Execute(row);e.Handled=true;}
    }
    private void ModelChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName!=nameof(HistoricalSummaryViewModel.Preview)) return;
        ColumnFilterPopup.IsOpen=false;
        SummaryGrid.Columns.Clear(); if(_model.Preview is not { } preview) return;
        var widths=new[]{65,65,110,210,145,120,155,110,160,140,160,105};
        var sorts=new[]{"Year","Period","Number","Cells[3]","TaxStatusDisplay","Cells[5]","Cells[6]","Cells[7]","Net","Tax","Total","Rate"};
        for(var i=0;i<12;i++)
        {
            var binding=new Binding($"Values[{i}]") {Mode=BindingMode.OneWay};
            if(i is >=8 and <=10) binding.StringFormat="{0:N0}";
            if(i==11) binding.StringFormat="{0:0.##%}";
            var style=new Style(typeof(TextBlock)); style.Setters.Add(new Setter(TextBlock.PaddingProperty,new Thickness(5,2,5,2)));
            if(i==4)style.Setters.Add(new Setter(ToolTipProperty,"«باطل شده» برای فاکتور برنامه از ابطال داخلی نمایش داده می‌شود؛ وضعیت ثبت در سامانه مودیان تغییر نکرده است."));
            if(i is 2 or 5 or 7 or >=8) {style.Setters.Add(new Setter(FlowDirectionProperty,FlowDirection.LeftToRight));style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty,TextAlignment.Right));}
            SummaryGrid.Columns.Add(new DataGridTextColumn {Header=preview.Headers[i],HeaderTemplate=HeaderTemplate(i),Binding=binding,SortMemberPath=sorts[i],Width=widths[i],ElementStyle=style});
        }
        RestoreSortIndicators();
    }
    private DataTemplate HeaderTemplate(int column)
    {
        var panel=new FrameworkElementFactory(typeof(DockPanel));
        var button=new FrameworkElementFactory(typeof(Button));
        button.SetValue(DockPanel.DockProperty,Dock.Left);button.SetValue(ContentControl.ContentProperty,"▾");
        button.SetValue(FrameworkElement.TagProperty,column);button.SetValue(FrameworkElement.WidthProperty,22d);
        button.SetValue(FrameworkElement.MinHeightProperty,26d);button.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,3,0));
        button.SetValue(Control.PaddingProperty,new Thickness(1));
        button.SetValue(ToolTipProperty,"فیلتر ستون: "+_model.Preview!.Headers[column]);
        button.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,"فیلتر ستون: "+_model.Preview.Headers[column]);
        var style=new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.BackgroundProperty,Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.White));
        style.Setters.Add(new Setter(Control.BorderBrushProperty,Brushes.LightSteelBlue));
        var active=new DataTrigger {Binding=new Binding(nameof(SummaryColumnFilter.IsActive)) {Source=_model.ColumnFilters[column]},Value=true};
        active.Setters.Add(new Setter(Control.BackgroundProperty,new SolidColorBrush(Color.FromRgb(255,225,135))));
        active.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.DarkBlue));style.Triggers.Add(active);
        button.SetValue(StyleProperty,style);button.AddHandler(Button.ClickEvent,new RoutedEventHandler(Filter_Click));panel.AppendChild(button);
        var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding());
        text.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);text.SetValue(TextBlock.TextAlignmentProperty,TextAlignment.Center);
        text.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);panel.AppendChild(text);
        return new DataTemplate {VisualTree=panel};
    }
    private void Filter_Click(object sender,RoutedEventArgs e)
    {
        e.Handled=true;
        _filterButton=(Button)sender;_filterColumn=(int)_filterButton.Tag;
        var filter=_model.ColumnFilters[_filterColumn];
        FilterTitle.Text=_model.Preview!.Headers[_filterColumn];FilterError.Text="";
        ContainsPanel.Visibility=filter.Kind==SummaryFilterKind.Text ? Visibility.Visible : Visibility.Collapsed;
        ExactPanel.Visibility=filter.Kind==SummaryFilterKind.Exact ? Visibility.Visible : Visibility.Collapsed;
        RangePanel.Visibility=filter.Kind is SummaryFilterKind.Number or SummaryFilterKind.Date ? Visibility.Visible : Visibility.Collapsed;
        FilterText.Text=filter.Text;FilterFrom.Text=filter.From;FilterTo.Text=filter.To;
        var choices=_model.Choices(_filterColumn);FilterExact.ItemsSource=choices;FilterExact.SelectedItem=choices.FirstOrDefault(c=>c.Value==filter.Exact);
        RangeHint.Text=filter.Kind==SummaryFilterKind.Date ? "بازهٔ تاریخ شمسی؛ نمونه: ۱۴۰۳/۰۱/۰۱" : _filterColumn==11 ? "بازهٔ درصد؛ نمونه: ۱۰ یا ۹٫۵" : _filterColumn==2 ? "بازهٔ شمارهٔ صورتحساب" : "بازهٔ مبلغ به ریال";
        ColumnFilterPopup.PlacementTarget=_filterButton;ColumnFilterPopup.IsOpen=true;
        (filter.Kind==SummaryFilterKind.Text ? (Control)FilterText : filter.Kind==SummaryFilterKind.Exact ? FilterExact : FilterFrom).Focus();
    }
    private void ApplyFilter_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            _model.ApplyColumnFilter(_filterColumn,FilterText.Text,(FilterExact.SelectedItem as SummaryFilterChoice)?.Value,FilterFrom.Text,FilterTo.Text);
            CloseFilter();
        }
        catch(DataValidationException error) {FilterError.Text=error.Message;}
    }
    private void ClearFilter_Click(object sender,RoutedEventArgs e) {_model.ClearColumnFilter(_filterColumn);CloseFilter();}
    private void CloseFilter_Click(object sender,RoutedEventArgs e)=>CloseFilter();
    private void CloseFilter() {ColumnFilterPopup.IsOpen=false;_filterButton?.Focus();}
    private void Filter_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape) {CloseFilter();e.Handled=true;}
    }
    private void Reset_Click(object sender,RoutedEventArgs e) {ColumnFilterPopup.IsOpen=false;_model.ResetFilters();}
    private async void Select_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFileDialog {Title="انتخاب فایل برای پیش‌نمایش فاکتور کل",Filter="Excel (*.xlsx)|*.xlsx",CheckFileExists=true,Multiselect=false};
        if(dialog.ShowDialog(Window.GetWindow(this))==true) await _model.OpenAsync(dialog.FileName);
    }
    private void CustomExport_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var model=new SummaryExcelExportViewModel(_model.CaptureCustomExport(),new Infrastructure.Excel.InvoiceSummaryExcelExport());
            new Dialogs.SummaryExcelExportDialog(model).Open(Window.GetWindow(this));
        }
        catch(DataValidationException error) {_model.ShowInputError(error.Message);}
    }
    private async void ImportLegacy_Click(object sender,RoutedEventArgs e)
    {
        if(!_model.CanImportLegacy)return;
        var dialog=new Microsoft.Win32.OpenFileDialog {Title="افزودن سوابق از Excel — قالب قدیمی فاکتور کل",Filter="Excel (*.xlsx)|*.xlsx",CheckFileExists=true,Multiselect=false};
        if(dialog.ShowDialog(Window.GetWindow(this))==true)await _model.ImportLegacyAsync(dialog.FileName);
    }
}
