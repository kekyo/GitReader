////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Internal;
using GitReader.IO;
using GitReader.Primitive;
using GitReader.Structures;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader;

/// <summary>
/// Provides factory methods for creating repository instances.
/// </summary>
public sealed class RepositoryFactory
{
    internal RepositoryFactory()
    {
    }

    /// <summary>
    /// Opens a primitive repository at the specified path using the default file system.
    /// </summary>
    /// <param name="path">The path to the repository.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a PrimitiveRepository instance.</returns>
    /// <exception cref="System.ArgumentException">No Git repository was found at or above the specified path.</exception>
    /// <exception cref="System.NotSupportedException">The repository uses an unsupported format.</exception>
    /// <exception cref="System.IO.InvalidDataException">The repository configuration is invalid.</exception>
    /// <exception cref="System.OperationCanceledException">The operation was canceled.</exception>
    public Task<PrimitiveRepository> OpenPrimitiveAsync(
        string path, CancellationToken ct = default) =>
        this.OpenPrimitiveAsync(
            path, new StandardFileSystem(65536), LooseConcurrentScope.Default, ct);

    /// <summary>
    /// Opens a primitive repository at the specified path using a custom file system.
    /// </summary>
    /// <param name="path">The path to the repository.</param>
    /// <param name="fileSystem">The file system implementation to use.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a PrimitiveRepository instance.</returns>
    /// <exception cref="System.ArgumentException">No Git repository was found at or above the specified path.</exception>
    /// <exception cref="System.NotSupportedException">The repository uses an unsupported format.</exception>
    /// <exception cref="System.IO.InvalidDataException">The repository configuration is invalid.</exception>
    /// <exception cref="System.OperationCanceledException">The operation was canceled.</exception>
    public Task<PrimitiveRepository> OpenPrimitiveAsync(
        string path, IFileSystem fileSystem, CancellationToken ct = default) =>
        this.OpenPrimitiveAsync(
            path, fileSystem, LooseConcurrentScope.Default, ct);

    /// <summary>
    /// Opens a primitive repository at the specified path using a custom file system.
    /// </summary>
    /// <param name="path">The path to the repository.</param>
    /// <param name="fileSystem">The file system implementation to use.</param>
    /// <param name="concurrentScope">Concurrent scope.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a PrimitiveRepository instance.</returns>
    /// <exception cref="System.ArgumentException">No Git repository was found at or above the specified path.</exception>
    /// <exception cref="System.NotSupportedException">The repository uses an unsupported format.</exception>
    /// <exception cref="System.IO.InvalidDataException">The repository configuration is invalid.</exception>
    /// <exception cref="System.OperationCanceledException">The operation was canceled.</exception>
    public async Task<PrimitiveRepository> OpenPrimitiveAsync(
        string path, IFileSystem fileSystem, IConcurrentScope concurrentScope, CancellationToken ct = default)
    {
        var (gitPath, alternativePaths, workingPath) = await RepositoryAccessor.DetectLocalRepositoryPathAsync(
            path, fileSystem, ct);
        var repository = await PrimitiveRepository.OpenAsync(
            gitPath, alternativePaths, fileSystem, concurrentScope, ct);
        repository.workingPath = workingPath;
        return repository;
    }

    /// <summary>
    /// Opens a structured repository at the specified path using the default file system.
    /// </summary>
    /// <param name="path">The path to the repository.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a StructuredRepository instance.</returns>
    /// <exception cref="System.ArgumentException">No Git repository was found at or above the specified path.</exception>
    /// <exception cref="System.NotSupportedException">The repository uses an unsupported format.</exception>
    /// <exception cref="System.IO.InvalidDataException">The repository configuration is invalid.</exception>
    /// <exception cref="System.OperationCanceledException">The operation was canceled.</exception>
    public Task<StructuredRepository> OpenStructureAsync(
        string path, CancellationToken ct = default) =>
        this.OpenStructureAsync(
            path, new StandardFileSystem(65536), LooseConcurrentScope.Default, ct);

    /// <summary>
    /// Opens a structured repository at the specified path using a custom file system.
    /// </summary>
    /// <param name="path">The path to the repository.</param>
    /// <param name="fileSystem">The file system implementation to use.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a StructuredRepository instance.</returns>
    /// <exception cref="System.ArgumentException">No Git repository was found at or above the specified path.</exception>
    /// <exception cref="System.NotSupportedException">The repository uses an unsupported format.</exception>
    /// <exception cref="System.IO.InvalidDataException">The repository configuration is invalid.</exception>
    /// <exception cref="System.OperationCanceledException">The operation was canceled.</exception>
    public Task<StructuredRepository> OpenStructureAsync(
        string path, IFileSystem fileSystem, CancellationToken ct = default) =>
        this.OpenStructureAsync(
            path, fileSystem, LooseConcurrentScope.Default, ct);

    /// <summary>
    /// Opens a structured repository at the specified path using a custom file system.
    /// </summary>
    /// <param name="path">The path to the repository.</param>
    /// <param name="fileSystem">The file system implementation to use.</param>
    /// <param name="concurrentScope">Concurrent scope.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a StructuredRepository instance.</returns>
    /// <exception cref="System.ArgumentException">No Git repository was found at or above the specified path.</exception>
    /// <exception cref="System.NotSupportedException">The repository uses an unsupported format.</exception>
    /// <exception cref="System.IO.InvalidDataException">The repository configuration is invalid.</exception>
    /// <exception cref="System.OperationCanceledException">The operation was canceled.</exception>
    public async Task<StructuredRepository> OpenStructureAsync(
        string path, IFileSystem fileSystem, IConcurrentScope concurrentScope, CancellationToken ct = default)
    {
        var (gitPath, alternativePaths, workingPath) = await RepositoryAccessor.DetectLocalRepositoryPathAsync(
            path, fileSystem, ct);
        var repository = await StructuredRepository.OpenAsync(
            gitPath, alternativePaths, fileSystem, concurrentScope, ct);
        repository.workingPath = workingPath;
        return repository;
    }
}
