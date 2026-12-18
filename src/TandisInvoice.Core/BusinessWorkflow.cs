namespace TandisInvoice.Core;

public sealed record CompanyBankAccount
{
    public long Id {get;set;}
    public long Revision {get;set;}
    public string BankName {get;set;}="";
    public string IBAN {get;set;}="";
    public string CardNumber {get;set;}="";
    public string Information {get;set;}="";
    public bool IsDefault {get;set;}
    public string Label=>$"{BankName}{(IsDefault ? " — پیش‌فرض" : "")} — {IBAN}{(CardNumber.Length>0 ? " / کارت "+CardNumber : "")}";
}
public interface IBusinessWorkflowStore
{
    bool Available {get;}
    IReadOnlyList<CompanyBankAccount> BankAccounts();
    CompanyBankAccount SaveBankAccount(CompanyBankAccount value);
    void SetTaxStatus(HistoricalSummaryRow row,string status,string expectedStatus,bool confirmed);
}
