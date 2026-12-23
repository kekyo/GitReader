////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

internal sealed class UploadPack
{
    private const string Discovery = "/info/refs?service=git-upload-pack";
    private const string Service = "/git-upload-pack";
    private const string Heads = "refs/heads/";
    private const string Tags = "refs/tags/";
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    });

    private readonly FetchOptions options;
    private readonly Dictionary<string, string[]> capabilities = new();
    private string endpoint;
    private string? formatName;
    private ObjectFormat format;

    internal UploadPack(Uri url, FetchOptions options)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != "http" && url.Scheme != "https") ||
            url.UserInfo != "" || url.Query != "" || url.Fragment != "" ||
            (options.Authorization != null && url.Scheme != "https"))
            throw new ArgumentException("Expected an HTTP(S) repository URL. Authorization requires HTTPS.", nameof(url));
        endpoint = url.AbsoluteUri.TrimEnd('/');
        this.options = options;
    }

    private async Task RequestAsync(byte[]? body, Func<Packets, Task> consume, CancellationToken ct)
    {
        var type = "application/x-git-upload-pack-" + (body == null ? "advertisement" : "result");
        for (var redirects = 0; ; redirects++)
        {
            ct.ThrowIfCancellationRequested();
            var uri = new Uri(endpoint + (body == null ? Discovery : Service));
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, uri);
            request.Headers.Add("Git-Protocol", "version=2");
            request.Headers.Accept.ParseAdd(type);
            request.Headers.Authorization = options.Authorization;
            if (body != null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new("application/x-git-upload-pack-request");
            }
            using var response = options.Transport is { } transport ?
                await transport.SendAsync(request, ct) :
                await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (body == null && redirects < 5 && (int)response.StatusCode is 301 or 302 or 307 or 308 &&
                response.Headers.Location is { } location)
            {
                // Follow discovery redirects only and derive the POST endpoint from the final path.
                var next = new Uri(uri, location);
                if (uri.Authority != next.Authority || uri.Scheme != next.Scheme ||
                    next.UserInfo != "" || !next.AbsoluteUri.EndsWith(Discovery, StringComparison.Ordinal))
                    throw new HttpRequestException("Unsafe Git redirect.");
                endpoint = next.AbsoluteUri.Substring(0, next.AbsoluteUri.Length - Discovery.Length);
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, type, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Expected a Smart HTTP upload-pack response.");
            using var stream = await response.Content.ReadAsStreamAsync();
            await consume(new Packets(stream, options.MaxResponseBytes));
            return;
        }
    }

    internal async Task<RemoteRepository> DiscoverAsync(CancellationToken ct)
    {
        await RequestAsync(null, async packets =>
        {
            if (await packets.ReadAsync(ct) <= 0 || packets.Text() != "version 2")
                throw new NotSupportedException("Git protocol v2 is required.");
            while (await packets.ReadAsync(ct) != Packets.Flush)
            {
                var parts = packets.Text().Split(new[] { '=' }, 2);
                if (capabilities.ContainsKey(parts[0]))
                    throw new InvalidDataException("Duplicate Git capability.");
                capabilities.Add(parts[0], parts.Length == 1 ? Array.Empty<string>() : parts[1].Split(' '));
            }
        }, ct);
        if (!capabilities.TryGetValue("ls-refs", out var features))
            throw new NotSupportedException("The server does not support ls-refs.");
        formatName = capabilities.TryGetValue("object-format", out var formats) ? formats[0] : null;
        format = formatName switch
        {
            null or "sha1" => ObjectFormat.Sha1,
            "sha256" => ObjectFormat.Sha256,
            _ => throw new NotSupportedException("Unsupported Git object format.")
        };
        var arguments = new List<string> { "symrefs", "peel", "ref-prefix HEAD",
            "ref-prefix " + Heads, "ref-prefix " + Tags };
        if (features.Contains("unborn"))
            arguments.Add("unborn");

        string? branch = null;
        Hash? head = null;
        var names = new HashSet<string>();
        var branches = new List<RemoteReference>();
        var tags = new List<RemoteReference>();
        await RequestAsync(Packets.Command("ls-refs", formatName, arguments), async packets =>
        {
            while (await packets.ReadAsync(ct) != Packets.Flush)
            {
                var fields = packets.Text().Split(' ');
                if (fields.Length < 2 || !names.Add(fields[1]))
                    throw new InvalidDataException("Malformed or duplicate remote reference.");
                var name = fields[1];
                if (name == "HEAD")
                {
                    const string prefix = "symref-target:" + Heads;
                    var symref = fields.FirstOrDefault(f => f.StartsWith(prefix, StringComparison.Ordinal));
                    branch = symref?.Substring(prefix.Length);
                    if (fields[0] != "unborn")
                        head = ReadId(fields[0]);
                    continue;
                }
                var tag = name.StartsWith(Tags, StringComparison.Ordinal);
                if (!tag && !name.StartsWith(Heads, StringComparison.Ordinal))
                    continue;
                var peeled = fields.FirstOrDefault(f => f.StartsWith("peeled:", StringComparison.Ordinal));
                (tag ? tags : branches).Add(new RemoteReference(
                    name.Substring(tag ? Tags.Length : Heads.Length), ReadId(fields[0]),
                    peeled == null ? (Hash?)null : ReadId(peeled.Substring(7))));
            }
        }, ct);
        if (branch != null && !Nullable.Equals(head, branches.Find(b => b.Name == branch)?.Hash))
            throw new InvalidDataException("Inconsistent remote HEAD.");
        return new RemoteRepository(format, branch, branches, tags);
    }

    private Hash ReadId(string value) =>
        Hash.TryParse(value, format, out var id) && !id.IsZero ? id :
            throw new InvalidDataException("Invalid remote object ID.");

    // The caller owns a private staging directory until both files are verified.
    internal async Task<(string Name, HashSet<Hash> Boundaries)> DownloadAsync(
        string directory, IEnumerable<Hash> wants, IEnumerable<Hash> haves, CancellationToken ct,
        bool includeTags = false, int? depth = null, HashSet<Hash>? shallow = null)
    {
        if (!capabilities.TryGetValue("fetch", out var features))
            throw new NotSupportedException("The server does not support fetch.");
        if ((depth.HasValue || shallow?.Count > 0) && !features.Contains("shallow"))
            throw new NotSupportedException("The server does not support shallow history.");
        var boundaries = new HashSet<Hash>();
        // Without thin-pack every delta can be resolved inside this pack.
        var arguments = new List<string> { "ofs-delta" };
        if (includeTags)
            arguments.Add("include-tag");
        if (shallow != null)
            arguments.AddRange(shallow.Select(id => "shallow " + id));
        if (depth is { } limit)
            arguments.Add("deepen " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        arguments.AddRange(wants.Distinct().Select(id => "want " + id));
        arguments.AddRange(haves.Distinct().Select(id => "have " + id));
        arguments.Add("done");
        var pack = Path.Combine(directory, "incoming.pack");
        var index = Path.Combine(directory, "incoming.idx");
        using (var file = new FileStream(pack, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
        {
            await RequestAsync(Packets.Command("fetch", formatName, arguments), async packets =>
            {
                await packets.ReadAsync(ct);
                if (packets.Text() == "shallow-info")
                {
                    while (await packets.ReadAsync(ct) != Packets.Delimiter)
                    {
                        var line = packets.Text();
                        if (!line.StartsWith("shallow ", StringComparison.Ordinal))
                            throw new InvalidDataException("Unexpected shallow boundary change.");
                        var boundary = ReadId(line.Substring(8));
                        if (!depth.HasValue && shallow?.Contains(boundary) != true)
                            throw new NotSupportedException("The server requires a new shallow boundary.");
                        boundaries.Add(boundary);
                    }
                    await packets.ReadAsync(ct);
                }
                if (packets.Text() != "packfile")
                    throw new InvalidDataException("Expected a packfile section.");
                while (await packets.ReadAsync(ct) != Packets.Flush)
                {
                    if (packets.Length < 1)
                        throw new InvalidDataException("Missing pack side-band.");
                    var size = packets.Length - 1;
                    switch (packets.Buffer[0])
                    {
                        case 1:
                            await file.WriteAsync(packets.Buffer, 1, size, ct);
                            break;
                        case 2:
                            options.Progress?.Report(System.Text.Encoding.UTF8.GetString(packets.Buffer, 1, size));
                            break;
                        case 3:
                            throw new InvalidDataException(System.Text.Encoding.UTF8.GetString(packets.Buffer, 1, size));
                        default:
                            throw new InvalidDataException("Invalid pack side-band.");
                    }
                }
            }, ct);
        }
        var digest = await Task.Run(() => PackIndexer.Build(pack, index, format, options, ct), ct);
        var name = "pack-" + digest;
        File.Move(pack, Path.Combine(directory, name + ".pack"));
        File.Move(index, Path.Combine(directory, name + ".idx"));
        return (name, boundaries);
    }
}
