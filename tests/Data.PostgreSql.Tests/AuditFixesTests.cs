using Data.Conformance;

namespace Data.PostgreSql.Tests;

[Collection("postgresql")] public sealed class PostgreSqlAuditFixesTests(PostgreSqlFixture f) : AuditFixesConformance(f);
[Collection("postgresql")] public sealed class PostgreSqlAuditRound5Tests(PostgreSqlFixture f) : AuditRound5Conformance(f);
