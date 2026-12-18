using TandisInvoice.Core;

namespace TandisInvoice.App.ViewModels;

public sealed class CustomersViewModel(IMasterDataStore store, Func<string, bool>? confirmActive = null) : MasterListViewModel<Customer>(confirmActive)
{
    public IReadOnlyList<KeyValuePair<string, string>> PersonTypes { get; } =
    [new("", "تعیین نشده"), new("Natural", "حقیقی"), new("Legal", "حقوقی")];
    protected override Customer Copy(Customer value) => value with { };
    protected override long Id(Customer value) => value.Id;
    protected override bool IsActive(Customer value) => value.IsActive;
    protected override IReadOnlyList<Customer> Search(string search) => store.SearchCustomers(search);
    protected override Customer Save(Customer value) => store.SaveCustomer(value);
    protected override void SetActive(long id, bool active) => store.SetCustomerActive(id, active);
}
