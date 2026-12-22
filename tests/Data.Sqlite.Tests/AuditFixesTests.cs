using Data.Conformance;

namespace Data.Sqlite.Tests;

[Collection("sqlite")] public sealed class SqliteAuditFixesTests(SqliteFixture f) : AuditFixesConformance(f);
[Collection("sqlite")] public sealed class SqliteAuditRound5Tests(SqliteFixture f) : AuditRound5Conformance(f);
[Collection("sqlite")] public sealed class SqliteAuditRound6Tests(SqliteFixture f) : AuditRound6Conformance(f);
[Collection("sqlite")] public sealed class SqliteAuditRound7Tests(SqliteFixture f) : AuditRound7Conformance(f);
[Collection("sqlite")] public sealed class SqliteAuditRound8Tests(SqliteFixture f) : AuditRound8Conformance(f);
[Collection("sqlite")] public sealed class SqliteNumericKeyTests(SqliteFixture f) : NumericKeyConformance(f);
[Collection("sqlite")] public sealed class SqliteStoredTypesTests(SqliteFixture f) : StoredTypesConformance(f);
[Collection("sqlite")] public sealed class SqliteCSharpTypesTests(SqliteFixture f) : CSharpTypesConformance(f);
[Collection("sqlite")] public sealed class SqliteUpsertDeadlockTests(SqliteFixture f) : UpsertDeadlockConformance(f);
[Collection("sqlite")] public sealed class SqliteFeaturesTests(SqliteFixture f) : FeaturesConformance(f);
