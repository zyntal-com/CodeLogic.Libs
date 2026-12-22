using Data.Conformance;

namespace Data.PostgreSql.Tests;

[Collection("postgresql")] public sealed class PostgreSqlAuditFixesTests(PostgreSqlFixture f) : AuditFixesConformance(f);
[Collection("postgresql")] public sealed class PostgreSqlAuditRound5Tests(PostgreSqlFixture f) : AuditRound5Conformance(f);
[Collection("postgresql")] public sealed class PostgreSqlAuditRound6Tests(PostgreSqlFixture f) : AuditRound6Conformance(f);
[Collection("postgresql")] public sealed class PostgreSqlAuditRound7Tests(PostgreSqlFixture f) : AuditRound7Conformance(f);
[Collection("postgresql")] public sealed class PostgreSqlAuditRound8Tests(PostgreSqlFixture f) : AuditRound8Conformance(f);
[Collection("postgresql")] public sealed class PostgreSqlNumericKeyTests(PostgreSqlFixture f) : NumericKeyConformance(f);
[Collection("postgresql")] public sealed class PostgreSqlStoredTypesTests(PostgreSqlFixture f) : StoredTypesConformance(f);
[Collection("postgresql")] public sealed class PostgreSqlCSharpTypesTests(PostgreSqlFixture f) : CSharpTypesConformance(f);
[Collection("postgresql")] public sealed class PostgreSqlUpsertDeadlockTests(PostgreSqlFixture f) : UpsertDeadlockConformance(f);
[Collection("postgresql")] public sealed class PostgreSqlFeaturesTests(PostgreSqlFixture f) : FeaturesConformance(f);
