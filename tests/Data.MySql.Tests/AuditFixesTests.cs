using Data.Conformance;

namespace Data.MySql.Tests;

[Collection("mysql")] public sealed class MySqlAuditFixesTests(MySqlFixture f) : AuditFixesConformance(f);
[Collection("mysql")] public sealed class MySqlAuditRound5Tests(MySqlFixture f) : AuditRound5Conformance(f);
[Collection("mysql")] public sealed class MySqlAuditRound6Tests(MySqlFixture f) : AuditRound6Conformance(f);
[Collection("mysql")] public sealed class MySqlAuditRound7Tests(MySqlFixture f) : AuditRound7Conformance(f);
[Collection("mysql")] public sealed class MySqlAuditRound8Tests(MySqlFixture f) : AuditRound8Conformance(f);
[Collection("mysql")] public sealed class MySqlNumericKeyTests(MySqlFixture f) : NumericKeyConformance(f);
[Collection("mysql")] public sealed class MySqlStoredTypesTests(MySqlFixture f) : StoredTypesConformance(f);
[Collection("mysql")] public sealed class MySqlCSharpTypesTests(MySqlFixture f) : CSharpTypesConformance(f);
[Collection("mysql")] public sealed class MySqlUpsertDeadlockTests(MySqlFixture f) : UpsertDeadlockConformance(f);
[Collection("mysql")] public sealed class MySqlFeaturesTests(MySqlFixture f) : FeaturesConformance(f);
