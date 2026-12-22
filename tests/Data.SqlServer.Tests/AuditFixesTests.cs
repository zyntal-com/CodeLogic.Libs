using Data.Conformance;

namespace Data.SqlServer.Tests;

[Collection("sqlserver")] public sealed class SqlServerAuditFixesTests(SqlServerFixture f) : AuditFixesConformance(f);
[Collection("sqlserver")] public sealed class SqlServerAuditRound5Tests(SqlServerFixture f) : AuditRound5Conformance(f);
[Collection("sqlserver")] public sealed class SqlServerAuditRound6Tests(SqlServerFixture f) : AuditRound6Conformance(f);
[Collection("sqlserver")] public sealed class SqlServerAuditRound7Tests(SqlServerFixture f) : AuditRound7Conformance(f);
[Collection("sqlserver")] public sealed class SqlServerAuditRound8Tests(SqlServerFixture f) : AuditRound8Conformance(f);
[Collection("sqlserver")] public sealed class SqlServerNumericKeyTests(SqlServerFixture f) : NumericKeyConformance(f);
[Collection("sqlserver")] public sealed class SqlServerStoredTypesTests(SqlServerFixture f) : StoredTypesConformance(f);
[Collection("sqlserver")] public sealed class SqlServerCSharpTypesTests(SqlServerFixture f) : CSharpTypesConformance(f);
[Collection("sqlserver")] public sealed class SqlServerUpsertDeadlockTests(SqlServerFixture f) : UpsertDeadlockConformance(f);
[Collection("sqlserver")] public sealed class SqlServerFeaturesTests(SqlServerFixture f) : FeaturesConformance(f);
