using System.Text.Json.Nodes;
using CL.Data.Backup;

namespace Data.Conformance;

/// <summary>Helpers for tests that edit the files of a backup.</summary>
internal static class BackupTestFiles
{
    /// <summary>
    /// Removes the recorded file hashes, as in a backup written before hashes existed. Tests that edit rows files to
    /// reach the checks behind the hash comparison (row shape, types, loading) call this first; it also keeps them
    /// independent of the line endings the platform writes.
    /// </summary>
    public static void RemoveHashes(string directory)
    {
        var path = Path.Combine(directory, DataBackup.ManifestFile);
        var manifest = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var table in manifest["tables"]!.AsArray()) table!.AsObject().Remove("sha256");
        File.WriteAllText(path, manifest.ToJsonString());
    }
}
