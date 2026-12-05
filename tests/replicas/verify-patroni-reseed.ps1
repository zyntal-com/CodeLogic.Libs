param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
$compose = @('compose','-p',$Project,'-f',(Join-Path $PSScriptRoot 'postgres-cluster.yml'))
function Compose([string[]]$arguments) {
    $result = & docker @compose @arguments
    if ($LASTEXITCODE) { throw "Compose failed during $($arguments[0])." }
    return $result
}
function Members {
    return (Compose @('exec','-T','pg1','patronictl','-c','/etc/cl-data-patroni.yml','list','-f','json') | ConvertFrom-Json)
}
$deadline = [DateTime]::UtcNow.AddSeconds(90)
do {
    $members = Members
    $writer = ($members | Where-Object Role -eq 'Leader').Member
    $spare = ($members | Where-Object { $_.Role -eq 'Replica' -and $_.State -eq 'streaming' }).Member
    if ($writer -and $spare) { break }
    if ([DateTime]::UtcNow -gt $deadline) { throw 'No streaming spare in the test cluster.' }
    Start-Sleep 1
} while ($true)
$container = Compose @('ps','-q',$spare)
$network = "${Project}_default"
$key = [guid]::NewGuid().ToString('N')
$client = @('psql','-X','-v','ON_ERROR_STOP=1','-U','postgres','-Atc')
Compose (@('exec','-T',$writer) + $client + 'CREATE TABLE IF NOT EXISTS cl_reseed_probe (id text primary key, n int)')
& docker network disconnect $network $container
if ($LASTEXITCODE) { throw 'Could not isolate the spare.' }
try {
    Compose (@('exec','-T',$writer) + $client + "INSERT INTO cl_reseed_probe VALUES ('$key',1); UPDATE cl_reseed_probe SET n=2 WHERE id='$key'")
}
finally {
    & docker network connect --alias $spare $network $container
    if ($LASTEXITCODE) { throw 'Could not reconnect the spare.' }
}
# The leader and its synchronous standby remain available throughout this full native rebuild.
Compose @('exec','-T',$writer,'patronictl','-c','/etc/cl-data-patroni.yml','reinit','cl-data',$spare,'--force','--wait')
$deadline = [DateTime]::UtcNow.AddSeconds(90)
do {
    $value = & docker @compose exec -T $spare @client "SELECT n FROM cl_reseed_probe WHERE id='$key' AND pg_is_in_recovery()" 2>$null
    if ($LASTEXITCODE -eq 0 -and $value -eq '2') { break }
    if ([DateTime]::UtcNow -gt $deadline) { throw 'The rebuilt standby did not contain the committed row.' }
    Start-Sleep 1
} while ($true)
Write-Host "$spare contains the write made during the partition after a full Patroni reinitialization."
