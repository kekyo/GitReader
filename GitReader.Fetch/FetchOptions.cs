////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

/// <summary>Provides HTTP requests for Git protocol v2.</summary>
public interface IGitHttpTransport
{
    /// <summary>Sends one request without following redirects or forwarding credentials.</summary>
    /// <param name="request">Request owned by the caller. Do not dispose it.</param>
    /// <param name="ct">Token used to cancel communication.</param>
    /// <returns>A response owned by the caller. Return when headers are available to stream the pack.</returns>
    Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct);
}

/// <summary>Settings shared by discovery and object transfer.</summary>
public sealed class FetchOptions
{
    /// <summary>Optional caller-owned transport. The default uses a shared HTTP client without cookies.</summary>
    public IGitHttpTransport? Transport { get; set; }

    /// <summary>Optional Authorization header for HTTPS only. Never stored in the repository.</summary>
    public AuthenticationHeaderValue? Authorization { get; set; }

    /// <summary>Maximum number of response bytes per request, including packet framing.</summary>
    public long MaxResponseBytes { get; set; } = 4L << 30;

    /// <summary>Maximum total inflated and reconstructed bytes in a pack, including delta instructions.</summary>
    public long MaxExpandedBytes { get; set; } = 16L << 30;

    /// <summary>Maximum number of objects accepted in a pack.</summary>
    public int MaxObjects { get; set; } = 4_000_000;

    /// <summary>Optional recipient of progress messages from the server.</summary>
    public IProgress<string>? Progress { get; set; }

    /// <summary>Allow fetch to replace a tracking branch with a non-descendant. Defaults to false.</summary>
    public bool AllowNonFastForward { get; set; }
}
