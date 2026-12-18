using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using TandisInvoice.App.Controls;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;

namespace TandisInvoice.Tests;

public sealed class SettingsBackupPresentationTests
{
    [Theory]
    [InlineData(320)][InlineData(700)]
    public void HeadingAndReloadButtonKeepClearSpacingAtDifferentWidths(double width)=>WpfTest.Run(()=>
    {
        using var db=new TestDatabase();var view=new SettingsView(new(db.Store));var header=Named<Grid>(view,"SettingsHeader");
        header.Measure(new Size(width,double.PositiveInfinity));header.Arrange(new Rect(0,0,width,header.DesiredSize.Height));header.UpdateLayout();
        var heading=Named<TextBlock>(view,"SettingsHeading");var reload=Named<Button>(view,"ReloadSettingsButton");
        var headingBounds=heading.TransformToAncestor(header).TransformBounds(new Rect(heading.RenderSize));
        var reloadBounds=reload.TransformToAncestor(header).TransformBounds(new Rect(reload.RenderSize));
        // Grid coordinates may be mirrored by an RTL ancestor; the physical gap is invariant.
        Assert.Equal(FlowDirection.RightToLeft,header.FlowDirection);
        Assert.True(Math.Max(headingBounds.Left-reloadBounds.Right,reloadBounds.Left-headingBounds.Right)>=11.9);
        Assert.InRange(reloadBounds.Left,0,width);Assert.InRange(headingBounds.Right,0,width+.1);
        return Task.CompletedTask;
    });

    private static T Named<T>(FrameworkElement view,string name)=>Assert.IsType<T>(view.FindName(name));
    private static void TextBinding(FrameworkElement view,string name,string path,BindingMode mode=BindingMode.Default)
    {
        var binding=BindingOperations.GetBinding((TextBox)view.FindName(name),TextBox.TextProperty)!;
        Assert.Equal(path,binding.Path.Path);Assert.Equal(mode,binding.Mode);
    }
    private static void Command(FrameworkElement view,string name,System.Windows.Input.ICommand command)
        =>Assert.Same(command,Named<Button>(view,name).Command);
    private static void Layout(FrameworkElement view)
    {view.Measure(new Size(700,740));view.Arrange(new Rect(0,0,700,740));view.UpdateLayout();}

    [Fact]
    public void SettingsKeepEveryInputCommandAndHiddenValueWithRoutineActionsBeforeAdvanced()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();
        db.Store.SaveCompanySettings(new() {CompanyName="شرکت",NextInvoiceNumber=100,DefaultTaxBasisPoints=1000,
            EconomicNumber="12345678901",BankName="بانک",IBAN="IR"+new string('1',24),CardNumber=new string('2',16)});
        var original=db.Store.GetCompanySettings();var model=new SettingsViewModel(db.Store);var view=new SettingsView(model);
        await model.InitializeAsync();Layout(view);
        Assert.Equal(AppTypography.Family,view.FontFamily);Assert.Equal(FlowDirection.RightToLeft,view.FlowDirection);
        foreach(var pair in new Dictionary<string,string> {
            ["CompanyNameInput"]="Editor.CompanyName",["EconomicNumberInput"]="Editor.EconomicNumber",
            ["NationalIdentifierInput"]="Editor.NationalIdentifier",["PostalCodeInput"]="Editor.PostalCode",
            ["ProvinceInput"]="Editor.Province",["CityInput"]="Editor.City",["PhoneInput"]="Editor.Phone",
            ["AddressInput"]="Editor.Address",["BankNameInput"]="Editor.BankName",["IBANInput"]="IbanDigits",
            ["CardNumberInput"]="Editor.CardNumber",["TaxPercentageInput"]="TaxPercentage",["NextInvoiceNumberInput"]="NextInvoiceNumberText"})
            TextBinding(view,pair.Key,pair.Value);
        Assert.Equal(11,Named<DigitTextBox>(view,"EconomicNumberInput").DigitLimit);
        var advanced=Named<Expander>(view,"AdvancedSettings");Assert.False(advanced.IsExpanded);
        var parent=(StackPanel)advanced.Parent;
        Assert.True(parent.Children.IndexOf(Named<StackPanel>(view,"FormFeedbackPanel"))<parent.Children.IndexOf(advanced));
        Command(view,"SaveButton",model.SaveCommand);Command(view,"CancelSettingsButton",model.CancelCommand);
        Command(view,"ReloadSettingsButton",model.ReloadCommand);Command(view,"NewBankButton",model.NewBankCommand);
        Command(view,"EditBankButton",model.EditBankCommand);Command(view,"CheckExcelButton",model.CheckExcelCommand);
        Assert.False(model.CheckExcelCommand.CanExecute(null));
        Assert.Equal("BankAccounts",BindingOperations.GetBinding(Named<ComboBox>(view,"BankAccountSelection"),ItemsControl.ItemsSourceProperty)!.Path.Path);
        Assert.Equal("SelectedBank",BindingOperations.GetBinding(Named<ComboBox>(view,"BankAccountSelection"),ComboBox.SelectedItemProperty)!.Path.Path);
        advanced.IsExpanded=true;advanced.IsExpanded=false;
        Assert.False(model.HasUnsavedChanges);await model.SaveAsync();Assert.False(model.IsError,model.Message);
        Assert.Equal(original,db.Store.GetCompanySettings());
    });

    [Fact]
    public void BackupViewPreservesCommandsOptionsAndReadOnlyPathsWithoutStartingOperations()=>WpfTest.Run(async()=>
    {
        var service=new BackupProbe();var model=new BackupViewModel(service,_=>throw new InvalidOperationException("No automatic confirmation"));
        var view=new BackupView(model);await model.InitializeAsync();Layout(view);
        Assert.Empty(service.Calls);Assert.Equal(AppTypography.Family,view.FontFamily);Assert.Equal(FlowDirection.RightToLeft,view.FlowDirection);
        Assert.False(Named<Expander>(view,"AdvancedBackupSettings").IsExpanded);
        var advancedRestore=Named<Expander>(view,"AdvancedRestoreDetails");Assert.False(advancedRestore.IsExpanded);
        Assert.Contains(Named<TextBlock>(view,"RestoreResult"),((StackPanel)advancedRestore.Content).Children.OfType<TextBlock>());
        Command(view,"CreateBackupButton",model.BackupCommand);Command(view,"SaveBackupSettingsButton",model.SaveCommand);
        Command(view,"VerifyBackupButton",model.VerifyCommand);Command(view,"RestoreBackupButton",model.RestoreCommand);
        Command(view,"OpenRestoreReviewButton",model.OpenReviewCommand);
        var create=Named<Button>(view,"CreateBackupButton");Assert.Equal("ایجاد نسخه پشتیبان",create.Content);
        Assert.Same(view.FindResource("PrimaryButton"),create.Style);
        Assert.NotSame(create.Style,Named<Button>(view,"RestoreBackupButton").Style);
        TextBinding(view,"BackupDestinationPath","Destination");TextBinding(view,"KeepLastInput","KeepLastText");
        TextBinding(view,"IntervalHoursInput","IntervalHoursText");TextBinding(view,"SelectedBackupPath","SelectedBackup",BindingMode.OneWay);
        TextBinding(view,"RestoredEnvironmentPath","RestoredRoot",BindingMode.OneWay);
        Assert.True(Named<TextBox>(view,"SelectedBackupPath").IsReadOnly);Assert.True(Named<TextBox>(view,"RestoredEnvironmentPath").IsReadOnly);
        Assert.False(model.RestoreCommand.CanExecute(null));Assert.False(model.VerifyCommand.CanExecute(null));Assert.False(model.OpenReviewCommand.CanExecute(null));
        Assert.True(model.CanBackup);Assert.Equal(14,int.Parse(model.KeepLastText));Assert.False(model.Automatic);
        Named<DigitTextBox>(view,"KeepLastInput").SetCurrentValue(TextBox.TextProperty,"20");
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        Assert.True(model.HasUnsavedChanges);Assert.False(model.BackupCommand.CanExecute(null));
        await model.SaveAsync();Assert.False(model.IsError,model.Message);Assert.Equal(20,service.Current.KeepLast);
        Assert.True(model.BackupCommand.CanExecute(null));Assert.Equal(new[]{"save"},service.Calls);
    });

    [Fact]
    public void BusyFeedbackStaysReadableAndDuplicateBackupSubmissionsStayBlocked()=>WpfTest.Run(async()=>
    {
        var service=new BackupProbe {ReleaseCreate=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        var model=new BackupViewModel(service);var view=new BackupView(model);await model.InitializeAsync();
        var operation=model.BackupAsync();await service.CreateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Dispatcher.Yield(DispatcherPriority.DataBind);Layout(view);
            Assert.Contains("تهیه و اعتبارسنجی",model.BusyMessage);
            Assert.True(model.IsBusy);Assert.False(model.BackupCommand.CanExecute(null));Assert.False(model.SaveCommand.CanExecute(null));
            Assert.False(Named<Button>(view,"CreateBackupButton").IsEnabled);
            Assert.Equal(Visibility.Visible,Named<StackPanel>(view,"BackupProgress").Visibility);
            Assert.True(Named<StackPanel>(view,"BackupProgress").IsEnabled);
            model.BackupCommand.Execute(null);await model.BackupAsync();Assert.Equal(1,service.Creates);
        }
        finally {service.ReleaseCreate.SetResult(true);await operation;}
        await Dispatcher.Yield(DispatcherPriority.DataBind);Layout(view);
        Assert.False(model.IsError,model.Message);Assert.Equal(Visibility.Collapsed,Named<StackPanel>(view,"BackupProgress").Visibility);
        var feedback=Named<TextBlock>(view,"BackupFeedback");Assert.Equal(Visibility.Visible,feedback.Visibility);Assert.Equal(model.Message,feedback.Text);
        Assert.Equal(new[]{"create"},service.Calls);
    });

    [Fact]
    public void RestoreStillVerifiesBeforeConfirmationAndPreservesFailureAndCancellationGates()=>WpfTest.Run(async()=>
    {
        var service=new BackupProbe {RejectVerification=true};var allow=false;var prompts=0;
        var model=new BackupViewModel(service,text=> {prompts++;Assert.Contains("دادهٔ زنده بازنویسی نمی‌شود",text);return allow;});
        var view=new BackupView(model);await model.InitializeAsync();model.SelectedBackup="isolated-backup";
        await model.RestoreAsync();await Dispatcher.Yield(DispatcherPriority.DataBind);Layout(view);
        Assert.True(model.IsError);Assert.Equal(0,prompts);Assert.Equal(new[]{"verify"},service.Calls);
        var feedback=Named<TextBlock>(view,"BackupFeedback");Assert.Equal(Visibility.Visible,feedback.Visibility);
        Assert.Equal("پشتیبان معتبر نیست.",feedback.Text);Assert.Equal(Color.FromRgb(172,36,36),((SolidColorBrush)feedback.Foreground).Color);
        Assert.False(model.OpenReviewCommand.CanExecute(null));
        service.RejectVerification=false;await model.RestoreAsync();Assert.Equal(1,prompts);Assert.Empty(model.RestoredRoot);
        Assert.Equal(new[]{"verify","verify"},service.Calls);Assert.False(model.OpenReviewCommand.CanExecute(null));
        allow=true;await model.RestoreAsync();Assert.False(model.IsError,model.Message);Assert.Equal(2,prompts);
        Assert.Equal(new[]{"verify","verify","verify","restore"},service.Calls);
        Assert.Equal("isolated-review",model.RestoredRoot);Assert.True(model.OpenReviewCommand.CanExecute(null));
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        Assert.Equal(model.RestoreReport,Named<TextBlock>(view,"RestoreResult").Text);
        // Do not execute OpenReviewCommand: its unchanged handler launches a desktop process.
    });

    private sealed class BackupProbe : IBackupRecovery
    {
        public BackupOptions Current=new("isolated-destination");
        public List<string> Calls {get;}=[];
        public int Creates;
        public bool RejectVerification;
        public TaskCompletionSource<bool>? ReleaseCreate;
        public TaskCompletionSource<bool> CreateStarted {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public BackupOptions Options()=>Current;
        public void SaveOptions(BackupOptions options) {Calls.Add("save");Current=options;}
        public BackupResult Create()
        {
            Interlocked.Increment(ref Creates);Calls.Add("create");CreateStarted.SetResult(true);ReleaseCreate?.Task.GetAwaiter().GetResult();
            return new("isolated-backup","2026-10-26",3,"fixture");
        }
        public BackupResult Verify(string directory)
        {Calls.Add("verify");if(RejectVerification)throw new DataValidationException("پشتیبان معتبر نیست.");return new(directory,"2026-10-26",3,"fixture");}
        public RestoreResult RestoreIsolated(string directory) {Calls.Add("restore");return new("isolated-review","محیط بازیابی فقط برای مشاهده است.");}
        public BackupResult? CreateIfDue()=>throw new InvalidOperationException("Presentation must not schedule backups.");
    }
}
