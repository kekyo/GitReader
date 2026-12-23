////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader;

internal static class TestUtilities
{
    public static Task WriteAllTextAsync(string path, string? contents, CancellationToken ct = default)
    {
#if NETFRAMEWORK
        return Task.Run(() => File.WriteAllText(path, contents), ct);
#else
        return File.WriteAllTextAsync(path, contents, ct);
#endif
    }
    
    // Use fixed packs so the exact chains are available even when
    // the installed Git cannot create a reftable repository.
    internal static string GetDeltaRepositoryPath(ObjectFormat format, string storage) =>
        RepositoryTestsSetUp.GetBasePath((format, storage) switch
        {
            (ObjectFormat.Sha1, "files") => "delta-depth",
            (ObjectFormat.Sha1, "reftable") => "delta-formats/sha1-reftable",
            (ObjectFormat.Sha256, "files") => "delta-formats/sha256-files",
            (ObjectFormat.Sha256, "reftable") => "delta-formats/sha256-reftable",
            _ => throw new ArgumentException("Unknown delta repository.")
        });

    internal static Task InitializeAsync(string path, ObjectFormat format) =>
        RunGitCommandAsync(path, "-c init.defaultRefFormat=files -c init.defaultRefStorageFormat=files " +
            $"init --object-format={(format == ObjectFormat.Sha256 ? "sha256" : "sha1")} --initial-branch=main");

    public static Task RunGitCommandAsync(string workingDirectory, string arguments) =>
        arguments == "init" ? InitializeAsync(workingDirectory, ObjectFormat.Sha1) :
            RunGitCommandWithOutputAsync(workingDirectory, arguments);

    public static async Task<string> RunGitCommandWithOutputAsync(string workingDirectory, string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
#if NETFRAMEWORK
        await Task.Run(() => process.WaitForExit());
#else
        await process.WaitForExitAsync();
#endif
        var output = await outputTask;
        var error = await errorTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Git command failed: git {arguments}\nError: {error}");
        }

        return output;
    }
}
