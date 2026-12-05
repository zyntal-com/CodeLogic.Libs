param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
$compose = @('compose','-p',$Project,'-f',(Join-Path $PSScriptRoot 'sqlserver-ag.yml'))
function Sql([string]$node,[string]$query) {
    & docker @compose exec -T $node /opt/mssql-tools18/bin/sqlcmd -b -C -S localhost -U sa -P 'CL_data_ag_local123!' -Q $query
    if ($LASTEXITCODE) { throw "Availability group fixture setup failed on $node." }
}
foreach ($node in 'ag1','ag2') {
    Sql $node "CREATE MASTER KEY ENCRYPTION BY PASSWORD='CL_data_ag_master123!';
        CREATE CERTIFICATE endpoint_cert WITH SUBJECT='local fixture endpoint';
        BACKUP CERTIFICATE endpoint_cert TO FILE='/tmp/${node}.cer';
        CREATE ENDPOINT mirror STATE=STARTED AS TCP (LISTENER_PORT=5022)
        FOR DATABASE_MIRRORING (ROLE=ALL, AUTHENTICATION=CERTIFICATE endpoint_cert, ENCRYPTION=REQUIRED ALGORITHM AES);"
}
foreach ($node in 'ag1','ag2') {
    $peer = if ($node -eq 'ag1') { 'ag2' } else { 'ag1' }
    $file = Join-Path ([System.IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N') + '.cer')
    try {
        & docker @compose cp "${peer}:/tmp/${peer}.cer" $file
        if ($LASTEXITCODE) { throw 'Could not export public endpoint certificate.' }
        & docker @compose cp $file "${node}:/tmp/peer.cer"
        if ($LASTEXITCODE) { throw 'Could not import public endpoint certificate.' }
        & docker @compose exec -T -u root $node chmod 644 /tmp/peer.cer
        Sql $node "CREATE LOGIN mirror_peer WITH PASSWORD='CL_data_ag_endpoint123!';
            CREATE USER mirror_peer FOR LOGIN mirror_peer;
            CREATE CERTIFICATE peer_cert AUTHORIZATION mirror_peer FROM FILE='/tmp/peer.cer';
            GRANT CONNECT ON ENDPOINT::mirror TO mirror_peer;"
    }
    finally { if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file } }
}
Sql ag1 'CREATE DATABASE cl_data'
Sql ag1 "ALTER DATABASE cl_data SET RECOVERY FULL; BACKUP DATABASE cl_data TO DISK='/tmp/cl_data.bak'"
Sql ag1 "CREATE AVAILABILITY GROUP cl_ag WITH (CLUSTER_TYPE=NONE) FOR DATABASE cl_data REPLICA ON
    N'ag1' WITH (ENDPOINT_URL='TCP://ag1:5022', AVAILABILITY_MODE=SYNCHRONOUS_COMMIT, FAILOVER_MODE=MANUAL, SEEDING_MODE=AUTOMATIC, SECONDARY_ROLE(ALLOW_CONNECTIONS=ALL)),
    N'ag2' WITH (ENDPOINT_URL='TCP://ag2:5022', AVAILABILITY_MODE=SYNCHRONOUS_COMMIT, FAILOVER_MODE=MANUAL, SEEDING_MODE=AUTOMATIC, SECONDARY_ROLE(ALLOW_CONNECTIONS=ALL));"
Sql ag2 'ALTER AVAILABILITY GROUP cl_ag JOIN WITH (CLUSTER_TYPE=NONE); ALTER AVAILABILITY GROUP cl_ag GRANT CREATE ANY DATABASE;'
