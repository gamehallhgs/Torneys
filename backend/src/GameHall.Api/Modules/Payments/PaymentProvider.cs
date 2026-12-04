namespace GameHall.Api.Modules.Payments;

/// <param name="AmountCents">O que este pagamento cobra (a parte do jogador, ou o total se o líder paga por todos).</param>
public sealed record PaymentRequest(Guid TeamId, Guid UserId, int AmountCents, string Description);

public sealed record PaymentResult(bool Succeeded, string? Reference, string? FailureCode = null);

/// <summary>
/// Único ponto por onde passa um pagamento. Hoje só existe o fornecedor FALSO (aceita sempre); o fornecedor real entra na última
/// fase sem mexer no resto. Quem chama marca depois a equipa como paga (o gatilho da base de dados regista o 1.º pagamento do torneio).
/// </summary>
public interface IPaymentProvider
{
    Task<PaymentResult> ChargeAsync(PaymentRequest request, CancellationToken ct);
}

/// <summary>Fornecedor de pagamentos SIMULADO: não cobra nada, aceita sempre (e recusa montantes negativos).</summary>
public sealed class FakePaymentProvider : IPaymentProvider
{
    public Task<PaymentResult> ChargeAsync(PaymentRequest request, CancellationToken ct) =>
        Task.FromResult(request.AmountCents < 0
            ? new PaymentResult(false, null, "invalid_amount")
            : new PaymentResult(true, $"fake-{Guid.NewGuid():N}"));
}
