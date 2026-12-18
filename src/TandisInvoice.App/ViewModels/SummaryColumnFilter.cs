using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.App.ViewModels;

public enum SummaryFilterKind { Text, Exact, Number, Date }
public sealed record SummaryFilterChoice(string Label,string? Value);

// Presentation criteria only: never rewrites the source row or its financial values.
public sealed class SummaryColumnFilter(int column) : INotifyPropertyChanged
{
    public int Column {get;}=column;
    public SummaryFilterKind Kind=>Column switch {0 or 1 or 4=>SummaryFilterKind.Exact,3 or 5 or 6=>SummaryFilterKind.Text,7=>SummaryFilterKind.Date,_=>SummaryFilterKind.Number};
    public string Text {get;private set;}="";
    public string? Exact {get;private set;}
    public string From {get;private set;}="";
    public string To {get;private set;}="";
    private decimal? _minimum,_maximum;
    private DateOnly? _start,_end;
    public bool IsActive=>Text.Length>0 || Exact is not null || From.Length>0 || To.Length>0;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Apply(string text="",string? exact=null,string from="",string to="")
    {
        // Parse all bounds first, so an invalid edit leaves the previous filter intact.
        text=text.Trim();from=from.Trim();to=to.Trim();
        decimal? minimum=null,maximum=null; DateOnly? start=null,end=null;
        if(Kind==SummaryFilterKind.Number)
        {
            minimum=ParseNumber(from);maximum=ParseNumber(to);
            if(minimum>maximum)throw new DataValidationException("حد پایین نباید از حد بالا بیشتر باشد.");
        }
        if(Kind==SummaryFilterKind.Date)
        {
            if(from.Length>0)start=InvoiceDates.ParsePersian(from);
            if(to.Length>0)end=InvoiceDates.ParsePersian(to);
            if(start>end)throw new DataValidationException("تاریخ شروع نباید پس از تاریخ پایان باشد.");
        }
        Text=Kind==SummaryFilterKind.Text ? text : "";Exact=Kind==SummaryFilterKind.Exact ? exact : null;
        From=Kind is SummaryFilterKind.Number or SummaryFilterKind.Date ? from : "";
        To=Kind is SummaryFilterKind.Number or SummaryFilterKind.Date ? to : "";
        _minimum=minimum;_maximum=maximum;_start=start;_end=end;
        PropertyChanged?.Invoke(this,new(nameof(IsActive)));
    }
    public void Clear()=>Apply();
    private decimal? ParseNumber(string text)
    {
        if(text.Length==0)return null;
        var value=PersianInput.NormalizeDigits(text).Replace('٬',',').Replace('٫','.');
        if(!Regex.IsMatch(value,@"^(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)(?:\.[0-9]+)?$") ||
            !decimal.TryParse(value,NumberStyles.AllowDecimalPoint|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var number) || (Column!=11 && decimal.Truncate(number)!=number))
            throw new DataValidationException(Column==11 ? "درصد نامعتبر است؛ نمونه: ۱۰ یا ۹٫۵ (بدون علامت درصد)." : "حد مبلغ یا شماره باید عدد صحیح نامنفی باشد.");
        return Column==11 ? number/100m : number;
    }
    public string ExactValue(HistoricalSummaryRow row)=>Column switch
    {
        0=>row.Year?.ToString(CultureInfo.InvariantCulture) ?? row.Cells[0],
        1=>row.Period is >=1 and <=4 ? new[]{"اول","دوم","سوم","چهارم"}[row.Period.Value-1] : row.Cells[1],
        4=>row.TaxStatusDisplay,
        _=>row.Cells[Column]
    };
    public bool Matches(HistoricalSummaryRow row)
    {
        if(!IsActive)return true;
        if(Kind==SummaryFilterKind.Text)return PersianInput.SearchKey(row.Cells[Column]).Contains(PersianInput.SearchKey(Text),StringComparison.OrdinalIgnoreCase);
        if(Kind==SummaryFilterKind.Exact)return PersianInput.SearchKey(ExactValue(row)).Equals(PersianInput.SearchKey(Exact),StringComparison.OrdinalIgnoreCase);
        if(Kind==SummaryFilterKind.Date)
        {
            try {var date=InvoiceDates.ParsePersian(row.Cells[7]);return (!_start.HasValue || date>=_start) && (!_end.HasValue || date<=_end);}
            catch(DataValidationException) {return false;}
        }
        decimal? number=Column switch {2=>row.Number,8=>row.Net,9=>row.Tax,10=>row.Total,11=>row.Rate,_=>null};
        return number.HasValue && (!_minimum.HasValue || number>=_minimum) && (!_maximum.HasValue || number<=_maximum);
    }
}
