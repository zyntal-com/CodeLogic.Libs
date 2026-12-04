using Data.Conformance;

namespace Data.PostgreSql.Tests;

[Collection("postgresql")] public sealed class PostgreSqlAuditFixesTests(PostgreSqlFixture f) : AuditFixesConformance(f);
