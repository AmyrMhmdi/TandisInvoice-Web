using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public abstract class EditorViewModel : INotifyPropertyChanged
{
    private bool _isBusy;
    private string _message = "";
    private bool _isError;
    private NotificationSeverity _severity;
    private string _busyMessage="در حال انجام عملیات…";
    public string BusyMessage {get=>_busyMessage;protected set {_busyMessage=value;Changed();}}
    public NotificationSeverity FeedbackSeverity => IsError ? NotificationSeverity.Error : _severity;
    public bool IsBusy { get => _isBusy; private set { _isBusy = value; Changed(); Changed(nameof(IsAvailable)); StateChanged(); } }
    public bool IsAvailable => !IsBusy;
    public string Message { get => _message; protected set { _message = value; Changed(); } }
    public bool IsError { get => _isError; private set { _isError = value; Changed(); } }
    public abstract bool HasUnsavedChanges { get; }
    public abstract Task InitializeAsync();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? FeedbackRequested;
    public void ShowInputError(string message) { IsError = true; Message = message; NotificationCenter.Publish(message, NotificationSeverity.Error); }
    protected void Warn(string message) { _severity = NotificationSeverity.Warning; Message = message; }
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected virtual void StateChanged() => CommandManager.InvalidateRequerySuggested();

    protected async Task RunAsync(Func<Task> action, string? success = "")
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyMessage="در حال انجام عملیات…";
        IsError = false;
        _severity = NotificationSeverity.Success;
        Message = "در حال انجام عملیات…";
        try
        {
            await action();
            if (success is not null) Message = success;
        }
        catch (DataValidationException exception) { IsError = true; Message = exception.Message; }
        catch (Exception exception)
        {
            Trace.TraceError("Master data operation failed: {0}", exception);
            IsError = true;
            Message = "عملیات انجام نشد؛ دسترسی به پایگاه داده را بررسی و دوباره تلاش کنید.";
        }
        finally
        {
            IsBusy = false;
            if (IsError || !string.IsNullOrEmpty(success) || (success is null && Message.Length > 0))
            {
                FeedbackRequested?.Invoke(this, EventArgs.Empty);
                NotificationCenter.Publish(Message, FeedbackSeverity);
            }
        }
    }
}

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) { if (CanExecute(parameter)) execute(); }
}

public sealed class AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null) : ICommand
{
    private bool _running;
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? parameter) => !_running && (canExecute?.Invoke() ?? true);
    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _running = true;
        CommandManager.InvalidateRequerySuggested();
        try { await execute(); }
        finally { _running = false; CommandManager.InvalidateRequerySuggested(); }
    }
}
