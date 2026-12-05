using Data.Conformance;

namespace Data.SqlServer.Tests;

[Collection("sqlserver")] public sealed class SqlServerAuditFixesTests(SqlServerFixture f) : AuditFixesConformance(f);
