using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
namespace TandisInvoice.Tests;
public sealed class RecoveryNumberPolicyTests
{
    private static RecoveryReservation R(long n,RecoveryReservationKind k=RecoveryReservationKind.Issued)=>new(n,k);
    [Fact] public void FinalizedNumbersRemainReservedWhileLostHistoricalInflationReverts()
    {
        var p=RecoveryNumberPolicy.Reconcile([R(10),R(20),R(25,RecoveryReservationKind.Historical)],[R(10)],true,30,11);
        Assert.True(p.OrdinaryIssuanceAllowed);Assert.Equal(21,p.NextNumber);
        Assert.Equal(RecoveryReservationKind.Missing,p.Reservations.Single(r=>r.Number==20).Kind);
        Assert.DoesNotContain(p.Reservations,r=>r.Number==25);
        RecoveryNumberPolicy.RequireReconstruction(p,20,false,"operator","paper invoice 20");
        Assert.Throws<DataValidationException>(()=>RecoveryNumberPolicy.RequireReconstruction(p,25,false,"operator","paper"));
        Assert.Throws<DataValidationException>(()=>RecoveryNumberPolicy.RequireReconstruction(p,20,true,"operator","paper"));
    }
    [Theory][InlineData(false,30L,11L)][InlineData(true,null,11L)][InlineData(true,30L,null)]
    public void UnreliableOrExplicitlyDisabledSequenceCannotIssue(bool reliable,long? previous,long? candidate)
    {var p=RecoveryNumberPolicy.Reconcile([R(10)],[R(10)],reliable,previous,candidate);Assert.False(p.OrdinaryIssuanceAllowed);Assert.Null(p.NextNumber);}
    [Fact] public void CandidateNumbersOutsideProtectedLedgerRequireReconciliation()
    {var p=RecoveryNumberPolicy.Reconcile([R(10)],[R(10),R(20)],true,11,21);Assert.False(p.Reconciled);Assert.False(p.OrdinaryIssuanceAllowed);}
    [Fact] public void LostReconstructionCanBeRecoveredInANewEpoch()
    {var p=RecoveryNumberPolicy.Reconcile([R(20,RecoveryReservationKind.Reconstructed)],[],true,21,1);RecoveryNumberPolicy.RequireReconstruction(p,20,false,"op","copy");Assert.Throws<DataValidationException>(()=>RecoveryNumberPolicy.RequireReconstruction(p,20,true,"op","copy"));}
    [Fact] public void CompletedClaimProvenanceSurvivesAnInvoicePresentInTheCandidate()
    {
        var p=RecoveryNumberPolicy.Reconcile([R(20,RecoveryReservationKind.Reconstructed)],[R(20)],true,21,21);
        Assert.Equal(RecoveryReservationKind.Reconstructed,p.Reservations.Single().Kind);
    }
    [Fact] public void ConflictingOrDuplicateEvidenceFailsClosed()
    {
        Assert.Throws<DataValidationException>(()=>RecoveryNumberPolicy.Reconcile([R(10),R(10)],[],true,11,1));
        Assert.Throws<DataValidationException>(()=>RecoveryNumberPolicy.Reconcile([R(10)],[R(10,RecoveryReservationKind.Historical)],true,11,11));
    }
    [Fact] public void MaximumValueStopsIssuanceWithoutOverflow()
    {var p=RecoveryNumberPolicy.Reconcile([R(long.MaxValue)],[R(long.MaxValue)],true,long.MaxValue,long.MaxValue);Assert.False(p.OrdinaryIssuanceAllowed);}
}
