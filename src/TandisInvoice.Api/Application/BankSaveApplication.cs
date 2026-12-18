using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api.Application;

// Shared V1 normalization/authorization for the legacy contract and keyed HTTP path.
// An absent or failing server policy cannot authorize a save.
public sealed class BankSaveApplication(ISandboxBankStore store,
    IAuthorizationService authorization, IHttpContextAccessor serverContext)
{
    public const string WritePolicy = "TandisSandboxBankWrite";

    public async Task<CompanyBankAccount> SaveAsync(BankSaveRequest request,
        CancellationToken cancellationToken = default)
    {
        var user = serverContext.HttpContext?.User;
        var identities = user?.Identities.Where(identity => identity.IsAuthenticated).ToArray();
        if (identities is not { Length: 1 } || string.IsNullOrWhiteSpace(identities[0].Name))
            throw new UnauthorizedAccessException("هویت تأییدشدهٔ کاربر لازم است.");
        var actor = identities[0].Name!;
        var authenticatedUser = new System.Security.Claims.ClaimsPrincipal(identities[0]);
        if (!(await authorization.AuthorizeAsync(authenticatedUser, null, WritePolicy)).Succeeded)
            throw new UnauthorizedAccessException("اجازهٔ ذخیرهٔ حساب بانکی وجود ندارد.");

        var normalized = Normalize(request);
        cancellationToken.ThrowIfCancellationRequested();
        return await store.SaveAsync(normalized, actor, cancellationToken);
    }

    public static BankSaveRequest Normalize(BankSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id == 0)
            throw new DataValidationException("شناسهٔ تاریخی صفر مبهم است؛ برای ایجاد حساب، شناسه باید تهی باشد.");
        if ((request.Id is null && request.Revision != 0) || request.Revision == long.MaxValue)
            throw new BankRevisionConflictException();
        // Exactly the V1 SaveBankAccount normalization and required-name check.
        var bank = MasterDataValidation.Normalize(new CompanySettings
        {
            CompanyName = "Bank validation", BankName = request.BankName,
            IBAN = request.IBAN, CardNumber = request.CardNumber,
            BankInformation = request.Information
        });
        if (string.IsNullOrWhiteSpace(bank.BankName))
            throw new DataValidationException("نام بانک الزامی است.");
        return request with
        {
            BankName = bank.BankName, IBAN = bank.IBAN, CardNumber = bank.CardNumber,
            Information = bank.BankInformation
        };
    }

    public Task<CompanyBankAccount> SaveOnceAsync(Guid key, BankSaveRequest request,
        IIdempotentSandboxBankStore idempotent, CancellationToken cancellationToken = default)
    {
        if (key == Guid.Empty) throw new DataValidationException("کلید معتبر درخواست لازم است.");
        // Reuse the existing authorization, trusted actor and exact V1 normalization path.
        return new BankSaveApplication(new KeyedStore(idempotent, key), authorization, serverContext)
            .SaveAsync(request, cancellationToken);
    }
    private sealed class KeyedStore(IIdempotentSandboxBankStore inner, Guid key) : ISandboxBankStore
    {
        public Task<CompanyBankAccount> SaveAsync(BankSaveRequest normalized, string actor, CancellationToken cancellationToken = default) =>
            inner.SaveOnceAsync(key, normalized, actor, cancellationToken);
    }
}
