// Executed by MySQL Shell on the first member of the disposable Docker fixture.
const cluster = session.runSql("SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name='mysql_innodb_cluster_metadata'").fetchOne()[0]
    ? dba.getCluster() : dba.createCluster('cldata');
for (const member of ['member2', 'member3']) {
    if (!cluster.status().defaultReplicaSet.topology[member + ':3306']) {
        cluster.addInstance('root:cl_data_local_cluster@' + member + ':3306', {recoveryMethod: 'clone'});
    }
}
cluster.setOption('consistency', 'BEFORE_AND_AFTER');
session.runSql('CREATE DATABASE IF NOT EXISTS cl_data');
