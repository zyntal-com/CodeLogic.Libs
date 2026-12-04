using Data.Conformance;

namespace Data.PostgreSql.Tests;

[Collection("postgresql")] public sealed class PostgreSqlExecutionFixesTests(PostgreSqlFixture f) : ExecutionFixesConformance(f);
