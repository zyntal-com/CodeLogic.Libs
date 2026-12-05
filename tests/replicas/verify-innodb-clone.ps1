param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
$compose = @('compose','-p',$Project,'-f',(Join-Path $PSScriptRoot 'mysql-cluster.yml'))
function Query([string]$node,[string]$sql) {
    $result = & docker @compose exec -T -e MYSQL_PWD=cl_data_local_cluster $node mysql -N -B -uroot -e $sql
    if ($LASTEXITCODE) { throw "Query failed on $node." }
    return $result
}
function Admin([string]$js) {
    & docker @compose exec -T $leader mysqlsh --js --uri "root:cl_data_local_cluster@${leader}:3306" -e $js
    if ($LASTEXITCODE) { throw 'MySQL Shell cluster operation failed.' }
}
$deadline = [DateTime]::UtcNow.AddSeconds(90)
do {
    $members = Query member1 "SELECT CONCAT(member_role,':',member_host) FROM performance_schema.replication_group_members WHERE member_state='ONLINE'"
    if (@($members).Count -eq 3) { break }
    if ([DateTime]::UtcNow -gt $deadline) { throw 'Three ONLINE members are required.' }
    Start-Sleep 1
} while ($true)
$leader = ($members | Where-Object { $_ -like 'PRIMARY:*' }) -replace '^PRIMARY:',''
$spare = ($members | Where-Object { $_ -like 'SECONDARY:*' } | Select-Object -First 1) -replace '^SECONDARY:',''
if ($leader -notmatch '^member[1-3]$' -or $spare -notmatch '^member[1-3]$') { throw 'Unexpected fixture topology.' }
$key = [guid]::NewGuid().ToString('N')
Query $leader 'CREATE TABLE IF NOT EXISTS cl_data.cl_clone_probe (id VARCHAR(32) PRIMARY KEY, n INT)'
Admin "dba.getCluster().removeInstance('${spare}:3306')"
try {
    Query $leader "START TRANSACTION; INSERT INTO cl_data.cl_clone_probe VALUES ('$key',1); UPDATE cl_data.cl_clone_probe SET n=2 WHERE id='$key'; COMMIT"
}
finally {
    Admin "dba.getCluster().addInstance('root:cl_data_local_cluster@${spare}:3306',{recoveryMethod:'clone'})"
}
$value = Query $spare "SELECT n FROM cl_data.cl_clone_probe WHERE id='$key' AND @@global.super_read_only=1"
if ($value -ne '2') { throw 'The cloned secondary did not contain the committed row.' }
Write-Host "$spare contained the independent transaction after native clone recovery."
