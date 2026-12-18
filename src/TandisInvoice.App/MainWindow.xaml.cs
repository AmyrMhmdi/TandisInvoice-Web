using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using TandisInvoice.Infrastructure.Backup;
using System.Windows.Threading;

namespace TandisInvoice.App;

public partial class MainWindow : Window
{
    private readonly ApplicationPaths _paths;
    private readonly bool _restricted;
    private readonly IBackupRecovery _backups;
    private readonly DispatcherTimer _backupTimer = new() { Interval=TimeSpan.FromMinutes(30) };
    private bool _maintenanceBusy;
    private readonly IMasterDataStore _store;
    private IBusinessWorkflowStore? Workflow=>_restricted ? null : new SqliteBusinessWorkflowStore(new SqliteConnectionFactory(_paths),_excelFiles);
    private readonly IInvoiceStore _invoices;
    private readonly IExcelSynchronization? _excel;
    private readonly ExcelPilotFiles? _excelFiles;
    public Task ExcelRecovery { get; private set; } = Task.CompletedTask;
    private int _currentIndex = -1;
    private bool _restoringSelection;
    private int _mouseDownSection=-1;
    public EditorViewModel? ActiveEditor { get; private set; }
    public Task CurrentPageLoad { get; private set; } = Task.CompletedTask;
    private readonly NavigationPage[] _pages =
    [
        new("داشبورد", "", ""),
        new("فاکتور جدید", "ثبت فاکتور جدید", ""),
        new("فاکتورها", "فهرست فاکتورها", ""),
        new("خریداران", "اطلاعات خریداران", ""),
        new("کالاها", "اطلاعات کالاها", ""),
        new("گزارش‌ها", "گزارش‌های کسب‌وکار", "گزارش‌گیری در این مرحله پیاده‌سازی نشده است."),
        new("تنظیمات", "تنظیمات شرکت", ""),
        new("پشتیبان‌گیری", "پشتیبان و بازیابی آزمایشی", ""),
        new("فاکتور کل", "پیش‌نمایش فاکتور کل", ""),
        new("سامانه", "خروجی Excel سامانه", "")
    ];

    public MainWindow(ApplicationPaths paths, IMasterDataStore? store = null, IInvoiceStore? invoices = null, IExcelSynchronization? excel = null, ExcelPilotFiles? pilotFiles = null,string? demoWorkbook = null)
    {
        _paths = paths;
        _restricted = DeploymentPolicy.IsRestricted(new SqliteConnectionFactory(paths));
        _store = store ?? new SqliteMasterDataStore(new SqliteConnectionFactory(paths));
        var recoveryMode=RecoveryActivation.Mode(paths);
        try { _excelFiles = pilotFiles ?? (recoveryMode is not null?new ExcelPilotFiles(paths.RootDirectory):ExcelPilotFiles.ForApplication()); }
        catch (DataValidationException) { _excelFiles = null; }
        _excel = recoveryMode is not null?null:excel ?? (_excelFiles is null ? null : new ExcelSynchronization(new SqliteConnectionFactory(paths), _excelFiles,demoWorkbook));
        _backups = new BackupRecoveryService(new SqliteConnectionFactory(paths), _excelFiles);
        if (_restricted) _excel = null;
        _invoices = invoices ?? new SqliteInvoiceStore(new SqliteConnectionFactory(paths), _excelFiles);
        InitializeComponent();
        if(recoveryMode=="Pilot"){Title+=" — TEST / بازیابی آزمایشی";WorkspaceStatus.Text="TEST — نصب آزمایشی بازیابی‌شده؛ مجوز تولیدی صادر نشده است.";}
        ToastService.Initialize();
        Controls.FormKeyboard.Install(this);
        Controls.WheelScrolling.Install(this);
        Navigation.PreviewMouseLeftButtonDown+=(_,e)=>_mouseDownSection=SectionAt(e.OriginalSource as DependencyObject)?.IsSelected==true ? Navigation.SelectedIndex : -1;
        Navigation.PreviewMouseLeftButtonUp+=(_,e)=> {if(_mouseDownSection==Navigation.SelectedIndex && SectionAt(e.OriginalSource as DependencyObject)?.IsSelected==true) NavigateSelectedSection(); _mouseDownSection=-1;};
        Navigation.PreviewKeyDown+=(_,e)=> {if(e.Key==System.Windows.Input.Key.Enter) {NavigateSelectedSection();e.Handled=true;}};
        if(demoWorkbook is not null)
        {
            Title += " — DEMO / نسخهٔ نمایشی تک‌رایانه‌ای";
            WorkspaceStatus.Text="DEMO / TEST — فقط دادهٔ نمایشی؛ برای عملیات واقعی شرکت استفاده نشود";
            _pages[0]=new("داشبورد", "", "");
        }
        if (_restricted)
        {
            Title += " — بازیابی / فقط مشاهده / صدور غیرفعال";
            foreach (var index in new[]{1,3,4,5,6,7}) _pages[index] = _pages[index] with { Enabled=false };
            _pages[0] = new("داشبورد", "محیط بازیابی — فقط مشاهده", "صدور فاکتور، تغییر داده و نوشتن Excel در این کپی غیرفعال است. فاکتورها و سوابق را از فهرست بررسی کنید.");
        }
        else if (DeploymentPolicy.IsUnconfigured(new SqliteConnectionFactory(paths)))
        {
            Title += " — نصب جدید / صدور تولیدی غیرفعال";
            _pages[0] = new("داشبورد", "نصب جدید — نیازمند تعیین رایانهٔ مرکزی", "اطلاعات پایه و پیش‌نویس قابل ثبت است. برای جلوگیری از شماره‌گذاری مستقل روی چند رایانه، صدور تولیدی این نصب غیرفعال است؛ استقرار باید توسط پشتیبانی روی یک پایگاه دادهٔ مرکزی تأیید شود.");
        }
        Navigation.DisplayMemberPath = nameof(NavigationPage.Title);
        WorkspaceDatabasePath.Text=paths.DatabasePath;
        WorkspaceWorkbookPath.Text=demoWorkbook ?? "—";
        Navigation.ItemsSource = _pages;
        Navigation.SelectedIndex = 0;
        Loaded += (_, _) => ExcelRecovery = StartMaintenanceAsync();
        _backupTimer.Tick += async (_, _) => await BackupIfDueAsync();
        Closed += (_, _) => _backupTimer.Stop();
    }

    private async Task StartMaintenanceAsync()
    {
        await BackupIfDueAsync(); if (!_restricted) _backupTimer.Start();
    }
    private async Task BackupIfDueAsync()
    {
        if (_restricted || _maintenanceBusy || ActiveEditor?.IsBusy==true) return;
        _maintenanceBusy=true;
        try { if (await Task.Run(_backups.CreateIfDue) is { } result) NotificationCenter.Publish("پشتیبان خودکار اعتبارسنجی شد: " + result.CreatedAt,NotificationSeverity.Success); }
        catch(Exception error) {System.Diagnostics.Trace.TraceError("Automatic backup failed: {0}",error); NotificationCenter.Publish("پشتیبان خودکار کامل نشد؛ مقصد و وضعیت Excel را در بخش پشتیبان‌گیری بررسی کنید.",NotificationSeverity.Error);}
        finally {_maintenanceBusy=false;}
    }
    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        =>NavigateSelectedSection();
    private ListBoxItem? SectionAt(DependencyObject? source)=>source is null ? null : ItemsControl.ContainerFromElement(Navigation,source) as ListBoxItem;
    public void NavigateSelectedSection()
    {
        if (_restoringSelection || Navigation.SelectedItem is not NavigationPage page) return;
        if (!page.Enabled) return;
        if (ActiveEditor?.IsBusy == true || !ConfirmDiscard())
        {
            _restoringSelection = true;
            Navigation.SelectedIndex = _currentIndex;
            _restoringSelection = false;
            return;
        }

        _currentIndex = Navigation.SelectedIndex;
        ActiveEditor = null;
        ModuleContent.Content = null;
        BindingOperations.ClearBinding(Navigation, IsEnabledProperty);
        Navigation.IsEnabled = true;
        PageTitle.Text = page.Title;
        PageHeading.Text = page.Heading;
        PageDescription.Text = page.Description;
        PageHeading.Visibility = string.IsNullOrEmpty(page.Heading) ? Visibility.Collapsed : Visibility.Visible;
        PageDescription.Visibility = string.IsNullOrEmpty(page.Description) ? Visibility.Collapsed : Visibility.Visible;

        UserControl? view = _currentIndex switch
        {
            1 => CreateInvoiceView(),
            2 => CreateInvoiceList(),
            3 => new CustomersView(new CustomersViewModel(_store)),
            4 => new ProductsView(new ProductsViewModel(_store)),
            7 => new BackupView(new BackupViewModel(_backups)),
            8 => CreateSummaryView(),
            9 => new TaxSystemView(new TaxSystemViewModel(new SqliteTaxExportSource(new SqliteConnectionFactory(_paths)),new TaxSystemExcelExport(),new TaxExportDefaults(_paths),new TaxInvoiceDetailsExcelExport(),()=>_store.GetCompanySettings().NationalIdentifier,new SqliteProductSstidStore(new SqliteConnectionFactory(_paths)))),
            6 => new SettingsView(new SettingsViewModel(_store, _excel, _excelFiles?.OutputDirectory ?? "",Workflow)),
            _ => null
        };
        ShowView(view);
        DashboardPanel.Visibility=_currentIndex==0 ? Visibility.Visible : Visibility.Collapsed;
        if(_currentIndex==0)
        {
            var dashboard=new DashboardViewModel(_invoices,()=>Navigation.SelectedIndex=1,ShowInvoice,_restricted,new SqliteInvoiceSummaryReader(new SqliteConnectionFactory(_paths)));
            DashboardPanel.DataContext=dashboard;
            CurrentPageLoad=dashboard.InitializeAsync();
        }
    }

    private InvoiceEditorView CreateInvoiceView(long? id = null,Action? back=null,string context="") => new(new InvoiceEditorViewModel(_store, _invoices, id, back: back ?? ShowInvoiceList, openInvoice: ShowInvoice, excel: _excel, readOnlyEnvironment: _restricted,summaryContext:context,corrections:new SqliteInvoiceCorrectionStore(new SqliteConnectionFactory(_paths),_excelFiles),workflow:Workflow,summaries:new SqliteInvoiceSummaryReader(new SqliteConnectionFactory(_paths))));
    private InvoiceListView CreateInvoiceList() => new(new InvoiceListViewModel(_invoices, ShowInvoice, _excel));
    private HistoricalSummaryView CreateSummaryView()
    {
        var factory=new SqliteConnectionFactory(_paths);
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),new SqliteHistoricalSummaryStore(factory,_excelFiles),summaries:new SqliteInvoiceSummaryReader(factory),details:new HistoricalInvoiceDetailReader(),detailImports:new SqliteHistoricalDetailStore(factory,_excelFiles),workflow:Workflow,masterData:new SqliteMasterDataStore(factory),legacyImports:new SqliteLegacyHistoryImportStore(factory,_excelFiles));
        var view=new HistoricalSummaryView(model);
        model.RecordOpenRequested+=row=>
        {
            if(ActiveEditor?.IsBusy==true || !ConfirmDiscard())return;
            void Back()
            {
                if(ActiveEditor?.IsBusy==true || !ConfirmDiscard())return;
                PageTitle.Text="فاکتور کل";PageDescription.Text="خلاصه‌های تاریخی و فاکتورهای برنامه — فقط خواندنی";ShowView(view,initialize:false);
                async Task Reload() {await model.ReloadStoredKeepingFiltersAsync();view.RestoreSortIndicators();}
                if(model.SourcePath.Length==0)CurrentPageLoad=Reload();
            }
            void Open()
            {
                PageTitle.Text=row.Source==SummaryRecordSource.Application ? "مشاهدهٔ فاکتور برنامه" : "مشاهدهٔ جزئیات تاریخی";
                PageDescription.Text=row.RecordLabel;
                if(row.Source==SummaryRecordSource.Application && row.ApplicationInvoiceId is { } id)
                    ShowView(CreateInvoiceView(id,Back,row.Details));
                else ShowView(new InvoiceDetailView(model.DetailFor(row) is { } detail
                    ? InvoiceDetailPresentation.FromExtraction(row,model.Preview!.Headers,detail,model.DetailPreview!,Back)
                    : InvoiceDetailPresentation.FromSummary(row,model.Preview!.Headers,Back)));
            }
            async Task LoadAndOpen() {await model.LoadStoredDetailAsync(row);Open();}
            if(row.Source==SummaryRecordSource.Historical)CurrentPageLoad=LoadAndOpen();else Open();
        };
        return view;
    }

    private void ShowInvoice(long id)
    {
        if (ActiveEditor?.IsBusy == true || !ConfirmDiscard()) return;
        PageTitle.Text = "مشاهده / ویرایش فاکتور";
        ShowView(CreateInvoiceView(id));
    }

    private void ShowInvoiceList()
    {
        if (ActiveEditor?.IsBusy == true || !ConfirmDiscard()) return;
        _restoringSelection = true;
        Navigation.SelectedIndex = 2;
        _restoringSelection = false;
        _currentIndex = 2;
        PageTitle.Text = "فاکتورها";
        ShowView(CreateInvoiceList());
    }

    private void ShowView(UserControl? view,bool initialize=true)
    {
        ActiveEditor = null;
        BindingOperations.ClearBinding(Navigation, IsEnabledProperty);
        Navigation.IsEnabled = true;
        PlaceholderPanel.Visibility = view is null ? Visibility.Visible : Visibility.Collapsed;
        ModuleContent.Content = view;
        CurrentPageLoad = Task.CompletedTask;
        if (view?.DataContext is EditorViewModel editor)
        {
            ActiveEditor = editor;
            CurrentPageLoad = initialize ? editor.InitializeAsync() : Task.CompletedTask;
            Navigation.SetBinding(IsEnabledProperty, new Binding(nameof(EditorViewModel.IsAvailable)) { Source = editor });
        }
    }

    private bool ConfirmDiscard() => ActiveEditor?.HasUnsavedChanges != true ||
        ConfirmationDialogs.Ask("تغییرات ذخیره نشده است. آن‌ها را کنار می‌گذارید؟", "کنار گذاشتن تغییرات", "ادامهٔ ویرایش");

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (ActiveEditor?.IsBusy == true || _maintenanceBusy)
        {
            e.Cancel = true;
            MessageBox.Show(this, "لطفاً تا پایان عملیات صبر کنید.", "تندیس", MessageBoxButton.OK,
                MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }
        e.Cancel = !ConfirmDiscard();
    }

    private sealed record NavigationPage(string Title, string Heading, string Description) { public bool Enabled {get;init;} = true; }
}
