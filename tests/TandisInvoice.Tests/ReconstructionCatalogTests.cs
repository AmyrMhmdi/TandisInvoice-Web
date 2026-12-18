using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;
public sealed class ReconstructionCatalogTests
{
    [Theory][InlineData("")][InlineData(",\"Missing\":null")][InlineData(",\"Missing\":[]")]
    public void EmptySqlJsonReservationListIsValid(string missing)
    {
        var text="{\"State\":{\"Epoch\":\"11111111-1111-4111-8111-111111111111\",\"Reconciled\":true}"+missing+"}";
        var value=ReconstructionCatalog.Parse(text);Assert.Equal(0,value.Missing.GetArrayLength());Assert.True(value.State.GetProperty("Reconciled").GetBoolean());
    }
    [Fact] public void MissingVerifiedStateFailsClosed()
    {Assert.Throws<InvalidOperationException>(()=>ReconstructionCatalog.Parse("{}"));}
}
