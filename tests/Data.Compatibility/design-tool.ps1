$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("cl-data-design-" + [guid]::NewGuid().ToString('N'))
$feed = Join-Path $work 'feed'
$bin = Join-Path $work 'tools'
$version = '5.0.0-test.' + [guid]::NewGuid().ToString('N')
$oldSources = $env:RestoreAdditionalProjectSources
$oldConnection = $env:CL_DATA_DESIGN_TEST_CS
function Invoke-Checked([string]$command, [string[]]$arguments) {
    & $command @arguments
    if ($LASTEXITCODE) { throw "$command failed (exit $LASTEXITCODE)." }
}
New-Item $feed -ItemType Directory -Force | Out-Null
Push-Location $work
try {
    foreach ($project in 'Common','Data','Data.MySql','Data.PostgreSql','Data.SqlServer','Data.Sqlite','Data.Design','Data.Tools') {
        Invoke-Checked dotnet @('pack', (Join-Path $root "CL.$project/CL.$project.csproj"), '-c','Release',
            "-p:Version=$version",'-p:CodeLogicFromNuGet=true','-o',$feed,'-v:q')
    }
    $env:RestoreAdditionalProjectSources = $feed
    Invoke-Checked dotnet @('tool','install','CodeLogic.Data.Tools','--version',$version,'--add-source',$feed,'--tool-path',$bin)
    $tool = Join-Path $bin 'dotnet-cl-data'
    $model = Join-Path $work 'Models'
    New-Item $model -ItemType Directory | Out-Null
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <WarningsAsErrors>CS1591</WarningsAsErrors>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="CodeLogic.Data.Sqlite" Version="$version" /></ItemGroup>
</Project>
"@ | Set-Content (Join-Path $model 'Models.csproj')
    @'
using CL.Data;
using CL.Data.Schema;
using CL.Data.Providers;
using CL.Data.Mapping;
using CodeLogic.Core.Results;
/// <summary>Example table used to round-trip design-time output.</summary>
[Table(Name = "cli_example")] public class Example {
    /// <summary>Stable key used to verify the generated migration.</summary>
    [Column(Primary = true)] public long Id { get; set; }
}
/// <summary>Selects the example table through the design-time factory contract.</summary>
public class CustomModel : IDataDesignModel {
    /// <inheritdoc />
    public Result<DataModelSnapshot> Capture(DataProvider provider) => DataModelSnapshot.Capture(
        provider, new() { Provider = provider.Name }, [EntityAccessorRegistry.Get<Example>().ValueOrThrow().Map]);
}
'@ | Set-Content (Join-Path $model 'Example.cs')
    Invoke-Checked dotnet @('build',$model,'-c','Release','-v:q')
    $dll = Join-Path $model 'bin/Release/net11.0/Models.dll'
    Invoke-Checked $tool @('migrations','baseline','sqlite',$dll,'baseline.json')
    Invoke-Checked $tool @('migrations','baseline','sqlite',$dll,'custom.json','--model','CustomModel')
    if ((Get-Content 'baseline.json' -Raw) -ne (Get-Content 'custom.json' -Raw)) { throw 'Incorrect custom design model.' }
    '{"Provider":"sqlite","Tables":[]}' | Set-Content 'empty.json'
    Invoke-Checked $tool @('migrations','add','sqlite',$dll,'empty.json','1.0.0/001',(Join-Path $model 'Changes'))
    if ((Get-Content 'baseline.json' -Raw) -ne (Get-Content (Join-Path $model 'Changes/snapshot.json') -Raw)) {
        throw 'Migration output snapshot differs from the baseline.'
    }
    $env:CL_DATA_DESIGN_TEST_CS = 'Data Source=' + (Join-Path $work 'cli.sqlite')
    @'
using CL.Data.Execution;
using CL.Data.Configuration;
using CL.Data.Sqlite;
using CL.Data.Migrations;
using CodeLogic.Core.Results;
await using var db = Database.Create("tool-test", SqliteDataProvider.Instance, new DataConnectionConfig {
    Provider = "sqlite", ConnectionString = Environment.GetEnvironmentVariable("CL_DATA_DESIGN_TEST_CS")
}).ValueOrThrow();
(await new MigrationRunner(db, [new Migration_1_0_0_1()]).MigrateAsync()).ValueOrThrow();
(await db.Repository<Example>().InsertAsync(new Example { Id = 42 })).ValueOrThrow();
(await db.ExecuteSqlAsync($"CREATE TABLE z_parent (a INTEGER NOT NULL, b INTEGER NOT NULL, PRIMARY KEY (a,b))")).ValueOrThrow();
(await db.ExecuteSqlAsync($"CREATE TABLE a_child (id INTEGER PRIMARY KEY, a INTEGER, b INTEGER, FOREIGN KEY (a,b) REFERENCES z_parent(a,b))")).ValueOrThrow();
'@ | Set-Content (Join-Path $model 'Program.cs')
    $projectFile = Join-Path $model 'Models.csproj'
    (Get-Content $projectFile -Raw).Replace('<TargetFramework>','<OutputType>Exe</OutputType><TargetFramework>') | Set-Content $projectFile
    Invoke-Checked dotnet @('run','--project',$model,'-c','Release')
    Invoke-Checked $tool @('scaffold','sqlite','CL_DATA_DESIGN_TEST_CS','-',(Join-Path $model 'Catalog.cs'))
    Invoke-Checked dotnet @('build',$model,'-c','Release','-v:q')
    Invoke-Checked $tool @('migrations','baseline','sqlite',$dll,'roundtrip.json','a_child','z_parent')
    $tables = (Get-Content 'roundtrip.json' -Raw | ConvertFrom-Json).Tables
    if ($tables[0].Name -ne 'z_parent' -or ($tables[1].ForeignKeys[0].Columns -join ',') -ne 'a,b') {
        throw 'The scaffold did not round-trip the composite foreign key in dependency order.'
    }
}
finally {
    Pop-Location
    $env:RestoreAdditionalProjectSources = $oldSources
    $env:CL_DATA_DESIGN_TEST_CS = $oldConnection
    if ((Split-Path (Resolve-Path $work) -Parent) -eq [System.IO.Path]::GetTempPath().TrimEnd([System.IO.Path]::DirectorySeparatorChar)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
