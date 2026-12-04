using Data.Conformance;

namespace Data.MySql.Tests;

[Collection("mysql")] public sealed class MySqlAuditFixesTests(MySqlFixture f) : AuditFixesConformance(f);
