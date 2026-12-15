$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Data.Compatibility.csproj'
$output = Join-Path $PSScriptRoot 'bin/compatibility'
$released = Join-Path $output 'released'
$current = Join-Path $output 'current'
dotnet build $project -c Release -p:UseReleasedData=true -o $released
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$apiTool = Join-Path $output 'tools'
if (-not (Get-Command (Join-Path $apiTool 'apicompat') -ErrorAction SilentlyContinue)) {
    dotnet tool install Microsoft.DotNet.ApiCompat.Tool --version 11.0.100 --tool-path $apiTool
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
dotnet build $project -c Release -p:CodeLogicFromNuGet=true -o $current
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$consumer = 'Data.Compatibility.dll'
# The released packages accept a newer CL.Common of the same major: run the released consumer and the released CL.Data
# with only CL.Common replaced by the current build.
$mixed = Join-Path $output 'mixed'
if (Test-Path $mixed) { Remove-Item $mixed -Recurse -Force }
Copy-Item -LiteralPath $released -Destination $mixed -Recurse
# Its own package dependencies come along, as NuGet would upgrade them with it.
foreach ($file in 'CL.Common.dll','System.IO.Hashing.dll','K4os.*.dll') {
    Copy-Item -Path (Join-Path $current $file) -Destination $mixed -Force
}
dotnet (Join-Path $mixed $consumer)
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet (Join-Path $current $consumer)
if ($LASTEXITCODE) { exit $LASTEXITCODE }
# Use current dependencies and runtime metadata with the unchanged released consumer.
Copy-Item -LiteralPath (Join-Path $released $consumer) -Destination (Join-Path $current $consumer)
dotnet (Join-Path $current $consumer)
if ($LASTEXITCODE) { exit $LASTEXITCODE }
foreach ($lib in 'Common','Data','Data.MySql','Data.PostgreSql','Data.Sqlite','Data.SqlServer') {
    & (Join-Path $apiTool 'apicompat') -l (Join-Path $released "CL.$lib.dll") -r (Join-Path $current "CL.$lib.dll") --enable-rule-cannot-change-parameter-name
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
