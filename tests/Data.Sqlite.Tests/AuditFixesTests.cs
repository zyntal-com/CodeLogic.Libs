using Data.Conformance;

namespace Data.Sqlite.Tests;

[Collection("sqlite")] public sealed class SqliteAuditFixesTests(SqliteFixture f) : AuditFixesConformance(f);
