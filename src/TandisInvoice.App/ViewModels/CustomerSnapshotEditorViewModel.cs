using System.Windows.Input;
using TandisInvoice.Core.Invoicing;
namespace TandisInvoice.App.ViewModels;

public sealed class CustomerSnapshotEditorViewModel : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Error {get;private set;}="";
    public int IdentifierDigitLimit=>Customer.PersonType=="Natural" ? 10 : 11;
    public string IdentifierLabel=>Customer.PersonType=="Natural" ? "کد ملی شخص حقیقی — ۱۰ رقم" : Customer.PersonType=="Legal" ? "شناسهٔ ملی شخص حقوقی — ۱۱ رقم" : "شناسه / کد ملی (نوع شخص در اطلاعات خریدار تعیین می‌شود)";
    public CustomerSnapshot Customer { get; }
    public bool Accepted { get; private set; }
    public event EventHandler? CloseRequested;
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    public CustomerSnapshotEditorViewModel(CustomerSnapshot snapshot, Action<CustomerSnapshot> apply)
    {
        Customer = snapshot with { };
        SaveCommand = new RelayCommand(() =>
        {
            try {var identifier=TandisInvoice.Core.MasterDataValidation.BuyerIdentifier(Customer.NationalIdentifier,Customer.PersonType);apply(Customer with {NationalIdentifier=identifier});Accepted=true;CloseRequested?.Invoke(this,EventArgs.Empty);}
            catch(TandisInvoice.Core.DataValidationException e) {Error=e.Message;PropertyChanged?.Invoke(this,new(nameof(Error)));}
        });
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }
}
