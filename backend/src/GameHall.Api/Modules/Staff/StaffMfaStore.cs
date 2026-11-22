using Dapper;
using Npgsql;

namespace GameHall.Api.Modules.Staff;

/// <summary>SQL do MFA do staff: métodos (TOTP), códigos de recuperação, códigos por email e passagem da sessão a «active».</summary>
public sealed class StaffMfaStore(NpgsqlDataSource db)
{
    // ---------- TOTP ----------

    public async Task<MfaMethodRow?> FindTotpAsync(Guid staffId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<MfaMethodRow>(new CommandDefinition(
            "SELECT id, staff_id, kind, secret_enc, confirmed_at, last_used_step FROM staff_mfa_methods WHERE staff_id = @Id AND kind = 'totp'",
            new { Id = staffId }, cancellationToken: ct));
    }

    /// <summary>Quantos TIPOS de método confirmados a conta tem (TOTP e passkey; duas passkeys contam como um tipo só).</summary>
    public async Task<int> CountConfirmedMethodsAsync(Guid staffId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(DISTINCT kind)::int FROM staff_mfa_methods WHERE staff_id = @Id AND confirmed_at IS NOT NULL",
            new { Id = staffId }, cancellationToken: ct));
    }

    /// <summary>Guarda um TOTP novo por confirmar, trocando um anterior que nunca chegou a ser confirmado.</summary>
    public async Task SavePendingTotpAsync(Guid id, Guid staffId, string secretEnc, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM staff_mfa_methods WHERE staff_id = @StaffId AND kind = 'totp' AND confirmed_at IS NULL",
            new { StaffId = staffId }, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, created_at) VALUES (@Id, @StaffId, 'totp', @SecretEnc, @Now)",
            new { Id = id, StaffId = staffId, SecretEnc = secretEnc, Now = now }, transaction: tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
    }

    /// <summary>Confirma o TOTP (uma só vez). True se este pedido foi o que o confirmou.</summary>
    public async Task<bool> ConfirmTotpAsync(Guid methodId, long step, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_mfa_methods SET confirmed_at = @Now, last_used_step = @Step, last_used_at = @Now WHERE id = @Id AND confirmed_at IS NULL",
            new { Id = methodId, Step = step, Now = now }, cancellationToken: ct)) == 1;
    }

    /// <summary>
    /// Regista o intervalo usado, de forma atómica: só funciona se for maior que o último aceite. Assim, dois pedidos
    /// em simultâneo com o mesmo código nunca passam os dois. True se este pedido ganhou.
    /// </summary>
    public async Task<bool> AcceptTotpStepAsync(Guid methodId, long step, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE staff_mfa_methods SET last_used_step = @Step, last_used_at = @Now
            WHERE id = @Id AND confirmed_at IS NOT NULL AND (last_used_step IS NULL OR last_used_step < @Step)
            """,
            new { Id = methodId, Step = step, Now = now }, cancellationToken: ct)) == 1;
    }

    // ---------- Passkeys ----------

    public async Task<IReadOnlyList<PasskeyRow>> ListPasskeysAsync(Guid staffId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<PasskeyRow>(new CommandDefinition(
            """
            SELECT id, staff_id, label, credential_id, public_key, sign_count, created_at, last_used_at
            FROM staff_mfa_methods WHERE staff_id = @Id AND kind = 'passkey' ORDER BY created_at
            """,
            new { Id = staffId }, cancellationToken: ct))).ToList();
    }

    public async Task<bool> CredentialExistsAsync(byte[] credentialId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM staff_mfa_methods WHERE credential_id = @Id)", new { Id = credentialId }, cancellationToken: ct));
    }

    /// <summary>Guarda uma passkey já verificada. False se o credential_id já existir (corrida entre dois registos).</summary>
    public async Task<bool> AddPasskeyAsync(Guid staffId, string label, NewPasskey key, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO staff_mfa_methods (id, staff_id, kind, label, credential_id, public_key, sign_count, aaguid, confirmed_at, created_at)
                VALUES (@Id, @StaffId, 'passkey', @Label, @CredentialId, @PublicKey, @SignCount, @AaGuid, @Now, @Now)
                """,
                new { Id = Guid.NewGuid(), StaffId = staffId, Label = label, key.CredentialId, key.PublicKey, SignCount = (long)key.SignCount, key.AaGuid, Now = now },
                cancellationToken: ct));
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    public async Task SetPasskeyUsedAsync(Guid methodId, long signCount, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_mfa_methods SET sign_count = GREATEST(sign_count, @Count), last_used_at = @Now WHERE id = @Id",
            new { Id = methodId, Count = signCount, Now = now }, cancellationToken: ct));
    }

    // ---------- Desafios WebAuthn ----------

    /// <summary>Guarda o desafio da sessão; um novo substitui os anteriores do mesmo tipo.</summary>
    public async Task SaveChallengeAsync(Guid sessionId, string purpose, string optionsJson, DateTime now, DateTime expiresAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM staff_webauthn_challenges WHERE session_id = @SessionId AND purpose = @Purpose",
            new { SessionId = sessionId, Purpose = purpose }, transaction: tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO staff_webauthn_challenges (id, session_id, purpose, options_json, created_at, expires_at)
            VALUES (@Id, @SessionId, @Purpose, @Json, @Now, @ExpiresAt)
            """,
            new { Id = Guid.NewGuid(), SessionId = sessionId, Purpose = purpose, Json = optionsJson, Now = now, ExpiresAt = expiresAt },
            transaction: tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
    }

    /// <summary>Gasta o desafio (uso único). Null se não existe, já foi usado ou expirou.</summary>
    public async Task<string?> TakeChallengeAsync(Guid sessionId, string purpose, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            """
            UPDATE staff_webauthn_challenges SET used_at = @Now
            WHERE session_id = @SessionId AND purpose = @Purpose AND used_at IS NULL AND expires_at > @Now
            RETURNING options_json
            """,
            new { SessionId = sessionId, Purpose = purpose, Now = now }, cancellationToken: ct));
    }

    // ---------- Códigos de recuperação ----------

    public async Task<(int Total, int Unused)> CountRecoveryCodesAsync(Guid staffId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleAsync<RecoveryCounts>(new CommandDefinition(
            "SELECT count(*)::int AS total, (count(*) FILTER (WHERE used_at IS NULL))::int AS unused FROM staff_recovery_codes WHERE staff_id = @Id",
            new { Id = staffId }, cancellationToken: ct));
        return (row.Total, row.Unused);
    }

    private sealed class RecoveryCounts
    {
        public int Total { get; set; }
        public int Unused { get; set; }
    }

    /// <summary>Substitui TODOS os códigos (usados ou não) por um conjunto novo.</summary>
    public async Task ReplaceRecoveryCodesAsync(Guid staffId, IReadOnlyList<string> hashes, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM staff_recovery_codes WHERE staff_id = @Id", new { Id = staffId }, transaction: tx, cancellationToken: ct));
        foreach (var hash in hashes)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO staff_recovery_codes (id, staff_id, code_hash, created_at) VALUES (@Id, @StaffId, @Hash, @Now)",
                new { Id = Guid.NewGuid(), StaffId = staffId, Hash = hash, Now = now }, transaction: tx, cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
    }

    /// <summary>Gasta um código de recuperação (uso único, atómico). True se existia e ainda não tinha sido usado.</summary>
    public async Task<bool> ConsumeRecoveryCodeAsync(Guid staffId, string hash, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_recovery_codes SET used_at = @Now WHERE staff_id = @StaffId AND code_hash = @Hash AND used_at IS NULL",
            new { StaffId = staffId, Hash = hash, Now = now }, cancellationToken: ct)) == 1;
    }

    // ---------- Código por email ----------

    public async Task<DateTime?> LastEmailCodeAtAsync(Guid sessionId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<DateTime?>(new CommandDefinition(
            "SELECT max(created_at) FROM staff_email_codes WHERE session_id = @Id", new { Id = sessionId }, cancellationToken: ct));
    }

    public async Task CreateEmailCodeAsync(Guid staffId, Guid sessionId, string purpose, string codeHash, DateTime now, DateTime expiresAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO staff_email_codes (id, staff_id, session_id, purpose, code_hash, created_at, expires_at)
            VALUES (@Id, @StaffId, @SessionId, @Purpose, @Hash, @Now, @ExpiresAt)
            """,
            new { Id = Guid.NewGuid(), StaffId = staffId, SessionId = sessionId, Purpose = purpose, Hash = codeHash, Now = now, ExpiresAt = expiresAt },
            cancellationToken: ct));
    }

    /// <summary>Só o código MAIS RECENTE da sessão vale (pedir outro anula o anterior). Uso único, atómico.</summary>
    public async Task<bool> ConsumeEmailCodeAsync(Guid sessionId, string purpose, string codeHash, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE staff_email_codes SET used_at = @Now
            WHERE code_hash = @Hash AND used_at IS NULL AND expires_at > @Now AND purpose = @Purpose
              AND id = (SELECT id FROM staff_email_codes
                        WHERE session_id = @SessionId AND purpose = @Purpose ORDER BY created_at DESC LIMIT 1)
            """,
            new { SessionId = sessionId, Purpose = purpose, Hash = codeHash, Now = now }, cancellationToken: ct)) == 1;
    }

    // ---------- Sessão ----------

    /// <summary>
    /// pending_mfa → active. O cookie é TROCADO por um novo (o do login deixa de valer): quem tivesse conseguido
    /// plantar o cookie anterior não herda a sessão já com MFA. False se a sessão já não está em pending_mfa.
    /// </summary>
    public async Task<bool> ActivateSessionAsync(Guid sessionId, string newTokenHash, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE staff_sessions
            SET state = 'active', mfa_verified_at = @Now, mfa_failed_count = 0, reauth_at = @Now,
                last_seen_at = @Now, token_hash = @Hash
            WHERE id = @Id AND ended_at IS NULL AND state = 'pending_mfa'
            """,
            new { Id = sessionId, Hash = newTokenHash, Now = now }, cancellationToken: ct)) == 1;
    }

    public async Task SetReauthAsync(Guid sessionId, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_sessions SET reauth_at = @Now, mfa_failed_count = 0 WHERE id = @Id AND ended_at IS NULL",
            new { Id = sessionId, Now = now }, cancellationToken: ct));
    }

    /// <summary>Soma uma falha de MFA à sessão e devolve o total.</summary>
    public async Task<int> AddMfaFailureAsync(Guid sessionId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "UPDATE staff_sessions SET mfa_failed_count = mfa_failed_count + 1 WHERE id = @Id RETURNING mfa_failed_count",
            new { Id = sessionId }, cancellationToken: ct));
    }

    /// <summary>Termina as sessões ainda por verificar (pending_mfa) da conta.</summary>
    public async Task EndPendingSessionsAsync(Guid staffId, string reason, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE staff_sessions SET ended_at = @Now, ended_reason = @Reason WHERE staff_id = @Id AND ended_at IS NULL AND state = 'pending_mfa'",
            new { Id = staffId, Reason = reason, Now = now }, cancellationToken: ct));
    }
}
