using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.Controls;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;

public sealed class Stage4UxMigrationTests
{
    [Fact]
    public void MigrationPreservesExistingCancelledSnapshotsRelationshipsAndAudit()
    {
        using var db=new TestDatabase(4);
        db.Scalar("""
            INSERT INTO Invoices (InvoiceNumber,Status,IssuedAt,CancelledAt,CancelledBy,CancellationReason,InvoiceDate,Notes,CustomerNameSnapshot)
            VALUES ('90','Cancelled','2026-10-16','2026-10-17','old user','old reason','2026-10-16','historical','Historical buyer');
            INSERT INTO Invoices (ReplacesInvoiceId,InvoiceDate,ProposedInvoiceNumber,CustomerNameSnapshot) VALUES (1,'2026-10-17',91,'Historical buyer');
            INSERT INTO AuditLogs (EntityType,EntityId,Action,DetailsJson) VALUES ('Invoice','1','OldAudit','{}');
            """);
        new DatabaseInitializer(db.Paths).Initialize(); new DatabaseInitializer(db.Paths).Initialize();
        Assert.Equal(7L, db.Scalar("PRAGMA user_version")); Assert.Equal(2L,db.Scalar("SELECT count(*) FROM Invoices"));
        Assert.Equal("historical",db.Scalar("SELECT Notes FROM Invoices WHERE Id=1"));
        Assert.Equal("old reason",db.Scalar("SELECT CancellationReason FROM Invoices WHERE Id=1"));
        Assert.Equal(1L,db.Scalar("SELECT ReplacesInvoiceId FROM Invoices WHERE Id=2"));
        Assert.Equal(91L,db.Scalar("SELECT ProposedInvoiceNumber FROM Invoices WHERE Id=2"));
        Assert.Equal(2L,db.Scalar("SELECT count(*) FROM InvoiceStatusHistory"));
        Assert.Equal(1L,db.Scalar("SELECT count(*) FROM AuditLogs")); Assert.Equal("ok",db.Scalar("PRAGMA integrity_check"));
        Assert.Throws<SqliteException>(()=>db.Scalar("UPDATE Invoices SET CancellationReason='changed' WHERE Id=1"));
    }
    [Fact]
    public void FailedMigrationRollsBackAllNewTriggersAndCanRetry()
    {
        using var db=new TestDatabase(4);
        db.Scalar("CREATE TRIGGER Invoices_CancellationImmutable BEFORE UPDATE ON Invoices BEGIN SELECT 1; END");
        Assert.Throws<SqliteException>(()=>new DatabaseInitializer(db.Paths).Initialize());
        Assert.Equal(4L,db.Scalar("PRAGMA user_version"));
        Assert.Equal(0L,db.Scalar("SELECT count(*) FROM sqlite_master WHERE name='Invoices_CancelIssuedOnly'"));
        db.Scalar("DROP TRIGGER Invoices_CancellationImmutable"); new DatabaseInitializer(db.Paths).Initialize();
        Assert.Equal(7L, db.Scalar("PRAGMA user_version"));
    }
    [Fact]
    public void CancellationConfirmationRequiresReasonAndKeepsPrimaryRight() => WpfTest.Run(()=>
    {
        var dialog=new ConfirmationDialog("پیام", "تأیید ابطال",requireReason:true);
        var confirm=(Button)dialog.FindName("ConfirmButton"); var cancel=(Button)dialog.FindName("CancelButton");
        Assert.Equal(1,Grid.GetColumn(confirm)); Assert.Equal(0,Grid.GetColumn(cancel)); Assert.True(cancel.IsDefault);
        var reason=(TextBox)dialog.FindName("ReasonInput"); Assert.True(reason.AcceptsReturn);
        confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.False(dialog.Confirmed);
        reason.Text="  علت آزمایشی  "; confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(dialog.Confirmed); Assert.Equal("علت آزمایشی",dialog.Reason);
        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.False(dialog.Confirmed); dialog.Close();
        return Task.CompletedTask;
    });
    [Fact]
    public void ToastCloseTemplateUsesNeutralHover() => WpfTest.Run(()=>
    {
        var styles=(ResourceDictionary)Application.LoadComponent(new Uri("/TandisInvoice.App;component/Styles.xaml",UriKind.Relative));
        var button=new Button { Style=(Style)styles["ToastCloseButton"] }; button.ApplyTemplate();
        Assert.False(button.Focusable);
        var hover=button.Template.Triggers.OfType<Trigger>().Single(t=>t.Property==UIElement.IsMouseOverProperty);
        var brush=Assert.IsType<SolidColorBrush>(Assert.IsType<Setter>(hover.Setters[0]).Value);
        Assert.Equal(brush.Color.R,brush.Color.G); Assert.Equal(brush.Color.G,brush.Color.B);
        return Task.CompletedTask;
    });
    [Fact]
    public void ClickingAlreadyFocusedSearchInputReopensWithoutSelecting() => WpfTest.Run(async()=>
    {
        var selector=new SuggestionComboBox { ItemsSource=new[] { new TandisInvoice.Core.Customer {Name="Buyer"} },DisplayMemberPath="Name" };
        var window=new Window { Content=selector,Opacity=0,ShowInTaskbar=false };
        try {
            window.Show(); selector.ApplyTemplate(); selector.Focus(); await System.Windows.Threading.Dispatcher.Yield();
            selector.IsDropDownOpen=false;
            var input=(TextBox)selector.Template.FindName("PART_EditableTextBox",selector);
            input.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) {RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent});
            Assert.True(selector.IsDropDownOpen); Assert.Null(selector.SelectedItem);
        } finally { window.Close(); }
    });
}
