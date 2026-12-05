param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
$compose = @('compose', '-p', $Project, '-f', (Join-Path $PSScriptRoot 'docker-compose.yml'))

function Invoke-Compose([string[]]$Arguments) {
    $result = & docker @compose @Arguments
    if ($LASTEXITCODE) { throw "Docker Compose failed during $($Arguments[0])." }
    return $result
}

foreach ($engine in 'pg', 'mysql') {
    $primary = "$engine-primary"
    $replica = "$engine-replica"
    $client = if ($engine -eq 'pg') { @('psql','-X','-v','ON_ERROR_STOP=1','-U','postgres','-d','cl_data','-Atc') }
        else { @('mysql','-uroot','-N','-B','cl_data','-e') }
    $key = [guid]::NewGuid().ToString('N')
    Invoke-Compose (@('exec','-T',$primary) + $client + 'CREATE TABLE IF NOT EXISTS cl_restart_probe (id VARCHAR(32) PRIMARY KEY, n INT NOT NULL)')
    Invoke-Compose @('stop',$replica)
    try {
        # A separate database client writes while the replica process is offline.
        Invoke-Compose (@('exec','-T',$primary) + $client + "BEGIN; INSERT INTO cl_restart_probe VALUES ('$key',1); UPDATE cl_restart_probe SET n=2 WHERE id='$key'; COMMIT;")
    }
    finally {
        Invoke-Compose @('start',$replica)
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    do {
        $query = @('exec','-T',$replica) + $client + "SELECT n FROM cl_restart_probe WHERE id='$key'"
        try {
            $value = & docker @compose @query 2>$null
            if ($LASTEXITCODE -eq 0 -and $value -eq '2') { break }
        } catch [System.Management.Automation.RemoteException] {
            # Windows PowerShell can turn stderr from a starting server into a terminating error.
        }
        if ([DateTime]::UtcNow -gt $deadline) { throw "$replica did not apply the transaction after restart." }
        Start-Sleep -Seconds 1
    } while ($true)
    Invoke-Compose (@('exec','-T',$primary) + $client + "DELETE FROM cl_restart_probe WHERE id='$key'")
    Write-Host "$replica applied the transaction committed during its outage."
}
