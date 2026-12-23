////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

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
}
