using Npgsql;

namespace Ledger.Api.Data;

public static class PostgresErrors
{
    public static bool IsDuplicateAccountCode(PostgresException ex) =>
        ex.SqlState == PostgresErrorCodes.UniqueViolation
        && ex.ConstraintName == "account_workspace_code_key";

    public static bool IsDuplicateIdempotencyKey(PostgresException ex) =>
        ex.SqlState == PostgresErrorCodes.UniqueViolation
        && ex.ConstraintName == "journal_entry_idempotency_key_key";

    public static bool IsUnbalancedEntry(PostgresException ex) =>
        ex.SqlState == PostgresErrorCodes.CheckViolation
        && ex.MessageText.Contains("unbalanced");

    public static bool IsCheckViolation(PostgresException ex) =>
        ex.SqlState == PostgresErrorCodes.CheckViolation;

    public static bool IsSerializationFailure(PostgresException ex) =>
        ex.SqlState == PostgresErrorCodes.SerializationFailure;
}