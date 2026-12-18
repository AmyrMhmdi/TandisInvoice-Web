using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public abstract class MasterListViewModel<T> : EditorViewModel where T : class, new()
{
    private T? _selected;
    private T _original = new();
    private bool _isEditing;
    private readonly Func<string, bool> _confirmActive;
    public event EventHandler? EditRequested;
    public bool LastEditSaved { get; private set; }
    public ObservableCollection<T> Items { get; } = [];
    public string SearchText { get; set; } = "";
    public T Editor { get; private set; } = new();
    public T? Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            Changed();
            if (!IsEditing) SetEditor(value is null ? new T() : Copy(value));
            StateChanged();
        }
    }
    public bool IsEditing { get => _isEditing; private set { _isEditing = value; Changed(); StateChanged(); } }
    public bool CanBrowse => !IsBusy && !IsEditing;
    public bool EditorEnabled => !IsBusy && IsEditing;
    public bool CanEdit => CanBrowse && Selected is not null;
    public bool IsEmpty => Items.Count == 0;
    public string EditorHeading => IsEditing ? "ورود اطلاعات — برای ثبت تغییرات ذخیره را بزنید" : "مشاهدهٔ اطلاعات — برای تغییر، ویرایش را بزنید";
    public string ToggleLabel => Selected is not null && IsActive(Selected) ? "غیرفعال کردن" : "فعال کردن";
    public override bool HasUnsavedChanges => IsEditing && (!Equals(Editor, _original) || ExtraChanges);
    protected virtual bool ExtraChanges => false;
    public ICommand SearchCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ToggleActiveCommand { get; }

    protected MasterListViewModel(Func<string, bool>? confirmActive = null)
    {
        _confirmActive = confirmActive ?? (label => ConfirmationDialogs.Ask("وضعیت رکورد انتخاب‌شده تغییر کند؟", label));
        SearchCommand = new AsyncCommand(InitializeAsync, () => CanBrowse);
        AddCommand = new RelayCommand(() => BeginEdit(new T()), () => CanBrowse);
        EditCommand = new RelayCommand(() => BeginEdit(Copy(Selected!)), () => CanEdit);
        SaveCommand = new AsyncCommand(SaveAsync, () => EditorEnabled);
        CancelCommand = new RelayCommand(() => { IsEditing = false; SetEditor(Selected is null ? new T() : Copy(Selected)); Message = "تغییرات ذخیره‌نشده کنار گذاشته شد."; }, () => EditorEnabled);
        ToggleActiveCommand = new AsyncCommand(ToggleAsync, () => CanEdit);
    }

    private void BeginEdit(T value)
    {
        LastEditSaved = false; SetEditor(value); IsEditing = true; Message = "";
        EditRequested?.Invoke(this, EventArgs.Empty);
    }

    public override Task InitializeAsync() => RunAsync(() => RefreshAsync(Selected is null ? 0 : Id(Selected)));

    public Task SaveAsync() => RunAsync(async () =>
    {
        var value = PrepareSave();
        var saved = await Task.Run(() => Save(value));
        LastEditSaved = true;
        IsEditing = false; // Save has committed; a failed list refresh must never allow a duplicate insert.
        SetEditor(Copy(saved));
        SearchText = "";
        Changed(nameof(SearchText));
        await RefreshAfterWriteAsync(Id(saved));
    }, "اطلاعات ذخیره شد.");

    private async Task ToggleAsync()
    {
        if (!_confirmActive(ToggleLabel)) return;
        await RunAsync(async () =>
        {
            var value = Selected!;
            await Task.Run(() => SetActive(Id(value), !IsActive(value)));
            await RefreshAfterWriteAsync(Id(value));
        }, "وضعیت با موفقیت تغییر کرد؛ رکورد در پایگاه داده نگهداری شد.");
    }

    private async Task RefreshAfterWriteAsync(long selectedId)
    {
        try { await RefreshAsync(selectedId); }
        catch (Exception exception)
        {
            Trace.TraceError("Data saved, but refreshing the list failed: {0}", exception);
            throw new DataValidationException("تغییرات در پایگاه داده ثبت شد، اما بارگذاری فهرست انجام نشد. برای مشاهدهٔ نتیجه، جستجو را دوباره بزنید.");
        }
    }

    private async Task RefreshAsync(long selectedId)
    {
        await BeforeRefreshAsync();
        var result = await Task.Run(() => Search(SearchText));
        Items.Clear();
        foreach (var item in result) Items.Add(item);
        Selected = Items.FirstOrDefault(item => IsVisible(item) && Id(item) == selectedId) ?? Items.FirstOrDefault(IsVisible);
        Changed(nameof(IsEmpty));
    }

    private void SetEditor(T value)
    {
        Editor = value;
        EditorChanged();
        _original = Copy(value);
        Changed(nameof(Editor));
    }

    protected override void StateChanged()
    {
        base.StateChanged();
        Changed(nameof(CanBrowse)); Changed(nameof(CanEdit)); Changed(nameof(EditorEnabled));
        Changed(nameof(EditorHeading)); Changed(nameof(ToggleLabel));
    }

    protected virtual void EditorChanged() { }
    protected virtual bool IsVisible(T value) => true;
    protected virtual Task BeforeRefreshAsync() => Task.CompletedTask;
    protected virtual T PrepareSave() => Copy(Editor);
    protected abstract T Copy(T value);
    protected abstract long Id(T value);
    protected abstract bool IsActive(T value);
    protected abstract IReadOnlyList<T> Search(string search);
    protected abstract T Save(T value);
    protected abstract void SetActive(long id, bool active);
}
