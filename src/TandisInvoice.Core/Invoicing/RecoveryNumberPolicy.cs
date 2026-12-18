namespace TandisInvoice.Core.Invoicing;

// Operator-supplied evidence only. Never infer a complete consumed-number ledger from MAX(number).
public enum RecoveryReservationKind { Issued, Historical, Missing, Reconstructed }
public sealed record RecoveryReservation(long Number,RecoveryReservationKind Kind);
public sealed record RecoveryNumberPlan(bool Reconciled,long? NextNumber,IReadOnlyList<RecoveryReservation> Reservations)
{
    public bool OrdinaryIssuanceAllowed=>Reconciled&&NextNumber is >0;
}
public static class RecoveryNumberPolicy
{
    public static RecoveryNumberPlan Reconcile(IEnumerable<RecoveryReservation> protectedLedger,
        IEnumerable<RecoveryReservation> candidateLedger,bool evidenceComplete,long? previousNext,long? candidateNext)
    {
        var before=Index(protectedLedger);var candidate=Index(candidateLedger);
        if(previousNext is <=0||candidateNext is <=0)throw new DataValidationException("شمارندهٔ بازیابی معتبر نیست.");
        var result=new SortedDictionary<long,RecoveryReservation>(candidate);
        foreach(var (number,reservation) in before)
        {
            if(candidate.TryGetValue(number,out var found))
            {
                if(reservation.Kind==RecoveryReservationKind.Historical&&found.Kind!=reservation.Kind
                    ||reservation.Kind!=RecoveryReservationKind.Historical&&found.Kind==RecoveryReservationKind.Historical)
                    throw new DataValidationException("مالکیت شمارهٔ پشتیبان با دفتر محافظت‌شده ناسازگار است.");
                // A completed reconstruction must not become available for a second reconstruction after another recovery.
                if(reservation.Kind==RecoveryReservationKind.Reconstructed)
                    result[number]=reservation;
                continue;
            }
            // Historical data is backup-authoritative. Only proven historical rows reach this category.
            if(reservation.Kind==RecoveryReservationKind.Historical)continue;
            result.Add(number,reservation with{Kind=reservation.Kind is RecoveryReservationKind.Issued or RecoveryReservationKind.Reconstructed?RecoveryReservationKind.Missing:reservation.Kind});
        }
        if(candidate.Any(pair=>pair.Value.Kind!=RecoveryReservationKind.Historical&&!before.ContainsKey(pair.Key)))evidenceComplete=false;
        long? next=null;
        if(evidenceComplete&&previousNext.HasValue&&candidateNext is {} restoredNext)
        {
            // Do not preserve a source counter inflated by historical imports or discarded draft/settings changes.
            var max=result.Values.Where(v=>v.Kind!=RecoveryReservationKind.Historical).Select(v=>v.Number).DefaultIfEmpty(0).Max();
            if(max<long.MaxValue){var value=Math.Max(restoredNext,max+1);if(value<long.MaxValue)next=value;}
        }
        return new(evidenceComplete,next,result.Values.ToArray());
    }
    public static void RequireReconstruction(RecoveryNumberPlan plan,long number,bool alreadyClaimed,string actor,string evidenceReference)
    {
        if(!plan.Reconciled||alreadyClaimed||string.IsNullOrWhiteSpace(actor)||string.IsNullOrWhiteSpace(evidenceReference)
            ||plan.Reservations.SingleOrDefault(r=>r.Number==number)?.Kind!=RecoveryReservationKind.Missing)
            throw new DataValidationException("بازسازی این شماره مجاز نیست؛ تطبیق سوابق، مدرک و رزرو استفاده‌نشده لازم است.");
        // Persistence must claim this number and write the standard invoice, manual tax status and audit atomically.
        // This eligibility check is not a lock and never authorizes ordinary issuance.
    }
    private static Dictionary<long,RecoveryReservation> Index(IEnumerable<RecoveryReservation> input)
    {
        var result=new Dictionary<long,RecoveryReservation>();
        foreach(var row in input)
            if(row.Number<=0||!Enum.IsDefined(row.Kind)||!result.TryAdd(row.Number,row))
                throw new DataValidationException("دفتر شماره‌های مصرف‌شده ناقص یا تکراری است؛ صدور مسدود می‌ماند.");
        return result;
    }
}
