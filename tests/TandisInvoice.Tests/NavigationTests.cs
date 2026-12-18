using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TandisInvoice.App;
using TandisInvoice.App.Views;

namespace TandisInvoice.Tests;

public sealed class NavigationTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void NativeWindowStaysLtr_ContentIsRtlAndBrandingDoesNotOverlap(double scale) => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var window = new MainWindow(database.Paths, database.Store);
        try
        {
            var root = Assert.IsType<Grid>(window.FindName("ContentRoot"));
            root.LayoutTransform = new ScaleTransform(scale, scale);
            root.Measure(new Size(1100, 800));
            root.Arrange(new Rect(0, 0, 1100, 800));
            root.UpdateLayout();
            Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
            Assert.Equal(WindowStyle.SingleBorderWindow, window.WindowStyle);
            Assert.Equal(FlowDirection.RightToLeft, root.FlowDirection);
            var branding = Assert.IsType<Grid>(window.FindName("BrandingPanel"));
            var title = Assert.IsType<TextBlock>(window.FindName("BrandTitle"));
            var subtitle = Assert.IsType<TextBlock>(window.FindName("BrandSubtitle"));
            var titleBounds = title.TransformToAncestor(branding).TransformBounds(new Rect(title.RenderSize));
            var subtitleBounds = subtitle.TransformToAncestor(branding).TransformBounds(new Rect(subtitle.RenderSize));
            Assert.True(titleBounds.Height > 0);
            Assert.True(subtitleBounds.Top >= titleBounds.Bottom + 7.9, "Branding must retain its vertical gap.");

            var navigation = Assert.IsType<ListBox>(window.FindName("Navigation"));
            var pageTitle = Assert.IsType<TextBlock>(window.FindName("PageTitle"));
            var description = Assert.IsType<TextBlock>(window.FindName("PageDescription"));
            var content = Assert.IsType<ContentControl>(window.FindName("ModuleContent"));
            string[] expected = ["داشبورد", "فاکتور جدید", "فاکتورها", "خریداران", "کالاها", "گزارش‌ها", "تنظیمات", "پشتیبان‌گیری", "فاکتور کل", "سامانه"];
            Assert.Equal(expected.Length, navigation.Items.Count);
            for (var index = 0; index < expected.Length; index++)
            {
                navigation.SelectedIndex = index;
                await window.CurrentPageLoad;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(expected[index], pageTitle.Text);
                switch (index)
                {
                    case 0:
                        Assert.Equal(Visibility.Collapsed, description.Visibility);
                        Assert.Equal(Visibility.Collapsed, ((Image)window.FindName("DashboardLogo")).Visibility);
                        Assert.False(((Expander)window.FindName("WorkspaceDetails")).IsExpanded);
                        break;
                    case 1: Assert.IsType<InvoiceEditorView>(content.Content); break;
                    case 2: Assert.IsType<InvoiceListView>(content.Content); break;
                    case 3: Assert.IsType<CustomersView>(content.Content); break;
                    case 4: Assert.IsType<ProductsView>(content.Content); break;
                    case 6: Assert.IsType<SettingsView>(content.Content); break;
                    case 7: Assert.IsType<BackupView>(content.Content); break;
                    case 8: Assert.IsType<HistoricalSummaryView>(content.Content); break;
                    case 9: Assert.IsType<TaxSystemView>(content.Content); break;
                    default: Assert.False(string.IsNullOrWhiteSpace(description.Text)); break;
                }
                if (window.ActiveEditor is { } editor) Assert.False(editor.IsError, editor.Message);
            }
            Assert.Equal(database.Paths.DatabasePath,((TextBlock)window.FindName("WorkspaceDatabasePath")).Text);
            root.UpdateLayout();
            var item = Assert.IsType<ListBoxItem>(navigation.ItemContainerGenerator.ContainerFromIndex(0));
            item.ApplyTemplate();
            var border = Assert.IsType<Border>(item.Template.FindName("ItemBorder", item));
            Assert.Equal(new Thickness(2), border.BorderThickness);
            Assert.True(border.RenderTransform.Value.IsIdentity);
            // Hover/focus triggers may only change colors; no padding, border-width or transform changes.
            foreach (var trigger in item.Template.Triggers.OfType<Trigger>().Where(t => t.Property == UIElement.IsMouseOverProperty || t.Property == UIElement.IsKeyboardFocusWithinProperty))
                foreach (var setter in trigger.Setters.OfType<Setter>())
                    Assert.True(setter.Property == Border.BackgroundProperty || setter.Property == Border.BorderBrushProperty);
        }
        finally { window.Close(); }
    });
}
