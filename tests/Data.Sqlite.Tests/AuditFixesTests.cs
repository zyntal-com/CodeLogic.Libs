using Data.Conformance;

namespace Data.Sqlite.Tests;

[Collection("sqlite")] public sealed class SqliteAuditFixesTests(SqliteFixture f) : AuditFixesConformance(f);
[Collection("sqlite")] public sealed class SqliteAuditRound5Tests(SqliteFixture f) : AuditRound5Conformance(f);
