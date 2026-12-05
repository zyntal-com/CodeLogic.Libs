using Data.Conformance;

namespace Data.SqlServer.Tests;

[Collection("sqlserver")] public sealed class SqlServerExecutionFixesTests(SqlServerFixture f) : ExecutionFixesConformance(f);
