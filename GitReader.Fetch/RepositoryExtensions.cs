////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Primitive;
using GitReader.Structures;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

/// <summary>Smart HTTP operations for GitReader.</summary>
public static class RepositoryExtensions
{
    /// <summary>Lists references without downloading objects.</summary>
    /// <param name="factory">The GitReader factory.</param>
    /// <param name="remoteUrl">Absolute HTTP or HTTPS URL without credentials, query or fragment.</param>
    /// <param name="options">Optional HTTP and size settings.</param>
    /// <param name="ct">Token used to cancel discovery.</param>
    /// <returns>References advertised by the remote repository.</returns>
    /// <exception cref="NotSupportedException">The server does not support Git protocol v2 or its object format is unsupported.</exception>
    public static Task<RemoteRepository> GetRemoteAsync(this RepositoryFactory factory,
        Uri remoteUrl, FetchOptions? options = null, CancellationToken ct = default) =>
        new UploadPack(remoteUrl, options ?? new()).DiscoverAsync(ct);

    /// <summary>Clones into a new directory and opens the structured repository.</summary>
    /// <param name="factory">The GitReader factory.</param>
    /// <param name="remoteUrl">HTTP(S) repository URL without credentials, query or fragment.</param>
    /// <param name="path">A local directory that does not yet exist.</param>
    /// <param name="options">Optional branch and transfer settings. Defaults to all branches without a checkout.</param>
    /// <param name="ct">Token used to cancel before publication.</param>
    /// <returns>The newly opened repository. Dispose it when finished.</returns>
    /// <exception cref="System.IO.IOException">The destination already exists or cannot be created.</exception>
    public static async Task<StructuredRepository> CloneStructureAsync(this RepositoryFactory factory,
        Uri remoteUrl, string path, CloneOptions? options = null, CancellationToken ct = default)
    {
        await Clone.CreateAsync(factory, remoteUrl, path, options ?? new(), ct);
        return await factory.OpenStructureAsync(path);
    }

    /// <summary>Clones into a new directory and opens the primitive repository.</summary>
    /// <param name="factory">The GitReader factory.</param>
    /// <param name="remoteUrl">HTTP(S) repository URL without credentials, query or fragment.</param>
    /// <param name="path">A local directory that does not yet exist.</param>
    /// <param name="options">Optional branch and transfer settings. Defaults to all branches without a checkout.</param>
    /// <param name="ct">Token used to cancel before publication.</param>
    /// <returns>The newly opened repository. Dispose it when finished.</returns>
    /// <exception cref="System.IO.IOException">The destination already exists or cannot be created.</exception>
    public static async Task<PrimitiveRepository> ClonePrimitiveAsync(this RepositoryFactory factory,
        Uri remoteUrl, string path, CloneOptions? options = null, CancellationToken ct = default)
    {
        await Clone.CreateAsync(factory, remoteUrl, path, options ?? new(), ct);
        return await factory.OpenPrimitiveAsync(path);
    }
}
