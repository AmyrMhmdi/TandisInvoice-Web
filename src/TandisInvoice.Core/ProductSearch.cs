using System.Text;

namespace TandisInvoice.Core;

// SQLite product read parity; deliberately leaves the verified customer adapter untouched.
public static class ProductSearch
{
    public const string AllCategories="همه";
    public static IComparer<string> NameOrder {get;}=Comparer<string>.Create((a,b)=>Compare(a,b,true));
    public static IComparer<string> UnitOrder {get;}=Comparer<string>.Create((a,b)=>Compare(a,b,false));
    public static IReadOnlyList<Product> Search(IEnumerable<Product> products,string? search="",string category=ProductCategories.Concrete)
    {
        if(category!=AllCategories&&!ProductCategories.IsValid(category))throw new DataValidationException("دستهٔ کالا معتبر نیست.");
        var key=PersianInput.SearchKey(search).ToUpperInvariant();
        bool Match(string? text)=>PersianInput.SearchKey(text).ToUpperInvariant().Contains(key,StringComparison.Ordinal);
        return products.Where(p=>(category==AllCategories||p.Category==category)&&(key.Length==0||Match(p.Name)||Match(p.ProductCode)))
            .OrderBy(p=>p.Name,NameOrder).ThenBy(p=>p.Id).Select(p=>p with {Name=p.Name??"",ProductCode=p.ProductCode??"",Unit=p.Unit??"",Sstid=p.Sstid??""}).ToArray();
    }
    private static int Compare(string? a,string? b,bool noCase)
    {
        var x=Encoding.UTF8.GetBytes(a??"");var y=Encoding.UTF8.GetBytes(b??"");
        byte Fold(byte c)=>noCase&&c is >=65 and <=90?(byte)(c+32):c;
        for(var i=0;i<Math.Min(x.Length,y.Length);i++)
        {var l=Fold(x[i]);var r=Fold(y[i]);if(l!=r)return l.CompareTo(r);if(noCase&&l==0)break;}
        return x.Length.CompareTo(y.Length);
    }
}
