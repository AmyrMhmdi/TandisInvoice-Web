using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TandisInvoice.App.Controls;

public static class WheelScrolling
{
    public static void Install(Window window)=>window.AddHandler(Mouse.PreviewMouseWheelEvent,new MouseWheelEventHandler(Handle),true);
    public static void Handle(object sender,MouseWheelEventArgs e)
    {
        if(e.Handled || e.Delta==0 || e.OriginalSource is not DependencyObject origin) return;
        var ancestors=Parents(origin).ToArray();
        var combo=ancestors.OfType<ComboBox>().FirstOrDefault() ?? ancestors.OfType<ComboBoxItem>().Select(ItemsControl.ItemsControlFromItemContainer).OfType<ComboBox>().FirstOrDefault();
        if(combo?.IsDropDownOpen==true) return;
        // Closed selectors must never change selection just because the page is scrolled.
        foreach(var viewer in ancestors.OfType<ScrollViewer>())
        {
            if(!CanScroll(viewer,e.Delta)) continue;
            var lines=SystemParameters.WheelScrollLines;
            var step=lines<0 ? viewer.ViewportHeight : Math.Max(1,lines)*(viewer.CanContentScroll ? 1 : 16);
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset-Math.Sign(e.Delta)*step);
            e.Handled=true; return;
        }
        if(combo is not null) e.Handled=true;
    }
    public static bool CanScroll(ScrollViewer viewer,int delta)=>delta>0 ? viewer.VerticalOffset>0 : viewer.VerticalOffset<viewer.ScrollableHeight;
    private static IEnumerable<DependencyObject> Parents(DependencyObject? source)
    {
        for(var current=source;current is not null;current=current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current)) yield return current;
    }
}
