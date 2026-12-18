using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class SummaryColumnFilterTests
{
    private static Window Host(HistoricalSummaryView view)
    {
        ((Popup)view.FindName("ColumnFilterPopup")).Opacity=0;
        var window=new Window {Content=view,Width=1100,Height=700,Opacity=0,ShowInTaskbar=false,ShowActivated=false};window.Show();return window;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);if(child is T match)yield return match;
            foreach(var nested in Descendants<T>(child))yield return nested;
        }
    }
    private static Button HeaderButton(DataGrid grid,int column)
    {
        grid.ScrollIntoView(grid.Items[0],grid.Columns[column]);grid.UpdateLayout();
        return Descendants<Button>(Descendants<DataGridColumnHeader>(grid).Single(h=>h.Column==grid.Columns[column])).Single();
    }
    [Theory]
    [InlineData(0,"1403",null,null,null,2)]
    [InlineData(1,"اول",null,null,null,2)]
    [InlineData(4,"اعلام شده",null,null,null,1)]
    [InlineData(4,"باطل شده",null,null,null,1)]
    [InlineData(3,null,"خریدار",null,null,1)]
    [InlineData(5,null,"demo",null,null,1)]
    [InlineData(6,null,"كفپوش",null,null,1)]
    [InlineData(2,null,null,"۳۰۰۲","۳۰۰۲",1)]
    [InlineData(7,null,null,"۱۴۰۳/۱/۱","۱۴۰۳/۱/۳۱",1)]
    [InlineData(8,null,null,"۱٬۰۰۰","۱٬۰۰۰",1)]
    [InlineData(9,null,null,"101",null,1)]
    [InlineData(10,null,null,null,"1100",1)]
    [InlineData(11,null,null,"۱۰","۱۰",2)]
    public void EveryColumnFiltersOriginalRowsWithInclusiveBounds(int column,string? exact,string? text,string? from,string? to,int count)
    {
        using var f=new SummaryFixture();var preview=f.Read();var filter=new SummaryColumnFilter(column);
        filter.Apply(text ?? "",exact,from ?? "",to ?? "");
        Assert.True(filter.IsActive);Assert.Equal(count,preview.Rows.Count(filter.Matches));
        filter.Clear();Assert.False(filter.IsActive);Assert.All(preview.Rows,r=>Assert.True(filter.Matches(r)));
    }
    [Fact]
    public void ExactIsNotContainsAndEmptyTextDoesNotHideBlankContracts()
    {
        using var f=new SummaryFixture();var rows=f.Read().Rows;var exact=new SummaryColumnFilter(4);exact.Apply(exact:"اعلام");Assert.DoesNotContain(rows,exact.Matches);
        var text=new SummaryColumnFilter(5);text.Apply(text:" ");Assert.All(rows,r=>Assert.True(text.Matches(r)));
        var normalized=new SummaryColumnFilter(3);normalized.Apply(text:"خيالي");Assert.All(rows,r=>Assert.True(normalized.Matches(r)));
    }
    [Theory]
    [InlineData(2,"3001.5","")][InlineData(8,"-1","")][InlineData(9,"bad","")]
    [InlineData(10,"2000","1000")][InlineData(11,"NaN","")]
    [InlineData(8,"1,2","")][InlineData(2,"1e3","")]
    [InlineData(7,"1403/13/01","")][InlineData(7,"1403/02/30","1403/01/01")]
    [InlineData(7,"1402/12/30","")]
    public void InvalidBoundsKeepThePreviousFilter(int column,string from,string to)
    {
        var filter=new SummaryColumnFilter(column);var previous=column==7 ? "1403/01/01" : "1";filter.Apply(from:previous);
        Assert.Throws<DataValidationException>(()=>filter.Apply(from:from,to:to));Assert.Equal(previous,filter.From);Assert.True(filter.IsActive);
    }
    [Fact]
    public void LeapDatesAndFractionalPercentRangesRemainExact()
    {
        using var f=new SummaryFixture();var row=f.Read().Rows[0];row.Rate=0.095m;
        var percent=new SummaryColumnFilter(11);percent.Apply(from:"۹٫۵",to:"۹٫۵");Assert.True(percent.Matches(row));row.Rate=0.09501m;Assert.False(percent.Matches(row));
        var date=new SummaryColumnFilter(7);date.Apply(from:"۱۴۰۳/۱۲/۳۰",to:"۱۴۰۴/۱/۱");row.Cells[7]="1403/12/30";Assert.True(date.Matches(row));
        row.Cells[7]="bad";Assert.False(date.Matches(row));
        row.Total=null;var amount=new SummaryColumnFilter(10);amount.Apply(from:"0");Assert.False(amount.Matches(row));
    }
    [Fact]
    public void QuickAndColumnFiltersCombineAndClearingPreservesSortAndTotals()=>WpfTest.Run(async()=>
    {
        using var f=new SummaryFixture();var vm=new HistoricalSummaryViewModel(new HistoricalSummaryReader());await vm.OpenAsync(f.PathName);
        vm.Rows.SortDescriptions.Add(new("Number",ListSortDirection.Descending));
        vm.Year="1403";vm.Period="اول";vm.Search="خیالی";vm.ApplyColumnFilter(8,from:"1000",to:"2000");
        vm.ApplyColumnFilter(7,from:"1403/02/01");Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("0 ریال",vm.FilteredTotals);
        vm.Status="اعلام شده";Assert.Empty(vm.Rows.Cast<HistoricalSummaryRow>());
        vm.ClearColumnFilter(7);Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("1,100 ریال",vm.FilteredTotals);Assert.True(vm.ColumnFilters[8].IsActive);
        vm.OnlyProblems=true;Assert.Empty(vm.Rows.Cast<HistoricalSummaryRow>());
        vm.ResetFilters();Assert.Equal(2,vm.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Equal(3002,vm.Rows.Cast<HistoricalSummaryRow>().First().Number);
        Assert.Equal("همه",vm.Year);Assert.Equal("همه",vm.Status);Assert.Equal("همه",vm.Period);Assert.Equal("",vm.Search);Assert.False(vm.OnlyProblems);
        Assert.All(vm.ColumnFilters,c=>Assert.False(c.IsActive));Assert.Contains("1,100 ریال",vm.FilteredTotals);
    });
    [Fact]
    public void AllTwelveHeadersHaveIndependentNonmodalMenusWithoutChangingSortOrOrder()=>WpfTest.Run(async()=>
    {
        using var f=new SummaryFixture();var vm=new HistoricalSummaryViewModel(new HistoricalSummaryReader());await vm.OpenAsync(f.PathName);
        var view=new HistoricalSummaryView(vm);var grid=(DataGrid)view.FindName("SummaryGrid");
        var window=Host(view);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            Assert.Equal(HistoricalSummaryReader.ExpectedHeaders,grid.Columns.Select(c=>c.Header));
            for(var i=0;i<12;i++)
            {
                var button=HeaderButton(grid,i);Assert.Equal(i,button.Tag);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));var popup=(Popup)view.FindName("ColumnFilterPopup");Assert.True(popup.IsOpen);Assert.False(popup.StaysOpen);
                Assert.Equal(vm.Preview!.Headers[i],((TextBlock)view.FindName("FilterTitle")).Text);
                var filter=vm.ColumnFilters[i];Assert.Equal(filter.Kind==SummaryFilterKind.Text,((StackPanel)view.FindName("ContainsPanel")).Visibility==Visibility.Visible);
                Assert.Equal(filter.Kind==SummaryFilterKind.Exact,((StackPanel)view.FindName("ExactPanel")).Visibility==Visibility.Visible);
                popup.IsOpen=false;
            }
            Assert.Equal("Number",grid.Columns[2].SortMemberPath);Assert.Equal("Total",grid.Columns[10].SortMemberPath);
            Assert.Equal(FlowDirection.RightToLeft,view.FlowDirection);Assert.Equal(ScrollBarVisibility.Auto,ScrollViewer.GetHorizontalScrollBarVisibility(grid));
            }
        finally {window.Close();}
    });
    [Fact]
    public void StoredRowsAutoLoadAndFilteringDoesNotWriteDatabaseOrWorkbook()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();Assert.Equal(2,f.Store.Import(f.Store.Prepare(f.Source.PathName)).Imported);
        var databaseHash=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var sourceHash=ExcelPilotFixture.Hash(f.Source.PathName);
        var vm=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Store);await vm.InitializeAsync();Assert.Equal("",vm.SourcePath);
        Assert.Equal(2,vm.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Equal(3,vm.Choices(4).Count);
        vm.ApplyColumnFilter(4,exact:"باطل شده");Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("0 ریال",vm.FilteredTotals);
        vm.ResetFilters();Assert.Contains("1,100 ریال",vm.FilteredTotals);
        Assert.Equal(databaseHash,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal(sourceHash,ExcelPilotFixture.Hash(f.Source.PathName));
    });
    [Fact]
    public void RejectedRowsRemainInspectableButNeverContributeToFilteredSales()=>WpfTest.Run(async()=>
    {
        using var f=new SummaryFixture();f.Edit(d=>ExcelXml.Value(d,"D2",""));
        var vm=new HistoricalSummaryViewModel(new HistoricalSummaryReader());await vm.OpenAsync(f.PathName);
        vm.ApplyColumnFilter(10,from:"1100",to:"1100");Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.False(vm.Rows.Cast<HistoricalSummaryRow>().Single().Accepted);
        Assert.Contains("0 ریال",vm.FilteredTotals);vm.OnlyProblems=true;Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());
        vm.ResetFilters();Assert.Equal(2,vm.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Contains("0 ریال",vm.FilteredTotals);
    });
    [Fact]
    public void MenuApplyClearAndDismissDoNotApplyInvalidOrUnconfirmedEdits()=>WpfTest.Run(async()=>
    {
        using var f=new SummaryFixture();var vm=new HistoricalSummaryViewModel(new HistoricalSummaryReader());await vm.OpenAsync(f.PathName);
        var view=new HistoricalSummaryView(vm);var grid=(DataGrid)view.FindName("SummaryGrid");var popup=(Popup)view.FindName("ColumnFilterPopup");
        var window=Host(view);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Loaded);window.UpdateLayout();var button=HeaderButton(grid,10);
            void Click(string name)=>((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Open()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            Open();((TextBox)view.FindName("FilterFrom")).Text="2200";Click("CloseColumnButton");Assert.False(popup.IsOpen);Assert.False(vm.ColumnFilters[10].IsActive);
            Open();((TextBox)view.FindName("FilterTo")).Text="1100";Click("ApplyColumnButton");Assert.False(popup.IsOpen);Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("1,100 ریال",vm.FilteredTotals);
            Open();((TextBox)view.FindName("FilterFrom")).Text="not a number";Click("ApplyColumnButton");Assert.True(popup.IsOpen);Assert.NotEmpty(((TextBlock)view.FindName("FilterError")).Text);Assert.Equal("1100",vm.ColumnFilters[10].To);
            Click("ClearColumnButton");Assert.False(popup.IsOpen);Assert.Equal(2,vm.Rows.Cast<HistoricalSummaryRow>().Count());Assert.False(vm.ColumnFilters[10].IsActive);
            }
        finally {window.Close();}
    });
}
