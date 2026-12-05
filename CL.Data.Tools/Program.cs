using System.Diagnostics;

/// <summary>Starts the SDK-hosted CL.Data design command installed alongside this tool.</summary>
internal static class Program
{
    /// <summary>Forwards the user's arguments to the version-matched design command and waits for it to finish.</summary>
    /// <param name="args">Scaffolding or migration command and its arguments.</param>
    /// <returns>The exit code reported by the child SDK process.</returns>
    internal static async Task<int> Main(string[] args)
    {
        // The SDK restores vendor drivers from their own NuGet packages. Both CodeLogic packages
        // therefore contain only CodeLogic-signed assemblies and use the normal release verifier.
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { UseShellExecute = false };
        foreach (var value in new[] { "run", "--file", Path.Combine(AppContext.BaseDirectory, "cl-data-command.cs"), "--" })
            start.ArgumentList.Add(value);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var command = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
        await command.WaitForExitAsync();
        return command.ExitCode;
    }
}
