////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Fetch;
using NUnit.Framework;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Tests;

[TestFixture]
public sealed class FetchTests
{
    private static readonly Uri Url = new("https://example.org/repo.git");

    private sealed class Transport : IGitHttpTransport
    {
        internal Func<HttpRequestMessage, string> Reply = _ => throw new InvalidOperationException();

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(Reply(request)));
            content.Headers.ContentType = new("application/x-git-upload-pack-" +
                (request.Method == HttpMethod.Get ? "advertisement" : "result"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static string Packet(string line) =>
        (Encoding.UTF8.GetByteCount(line) + 5).ToString("x4") + line + "\n";

    [TestCase("sha1", 40)]
    [TestCase("sha256", 64)]
    public async Task ListReferences(string format, int length)
    {
        var id = new string('a', length);
        var tag = new string('b', length);
        var count = 0;
        var transport = new Transport { Reply = request =>
        {
            Assert.That(request.Headers.GetValues("Git-Protocol"), Does.Contain("version=2"));
            if (count++ == 0)
            {
                Assert.That(request.RequestUri!.PathAndQuery, Is.EqualTo("/repo.git/info/refs?service=git-upload-pack"));
                return Packet("version 2") + Packet("object-format=" + format) + Packet("ls-refs=unborn") + "0000";
            }
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo("/repo.git/git-upload-pack"));
            Assert.That(request.Content!.ReadAsStringAsync().Result, Does.Contain("command=ls-refs"));
            return Packet($"{id} HEAD symref-target:refs/heads/trunk") +
                Packet($"{id} refs/heads/trunk") + Packet($"{tag} refs/tags/v1 peeled:{id}") + "0000";
        }};
        var remote = await Repository.Factory.GetRemoteAsync(Url, new FetchOptions { Transport = transport });
        Assert.That(count, Is.EqualTo(2));
        Assert.That(remote.DefaultBranch, Is.EqualTo("trunk"));
        Assert.That(remote.Branches[0].Hash, Is.EqualTo(Hash.Parse(id)));
        Assert.That(remote.Tags[0].Hash, Is.EqualTo(Hash.Parse(tag)));
        Assert.That(remote.Tags[0].Peeled, Is.EqualTo(Hash.Parse(id)));
    }

    [TestCase("ssh://example.org/repo")]
    [TestCase("git://example.org/repo")]
    [TestCase("file:///tmp/repo")]
    [TestCase("https://user:password@example.org/repo")]
    [TestCase("https://example.org/repo?secret=abc")]
    public void RejectInvalidUrl(string url) =>
        Assert.ThrowsAsync<ArgumentException>(() => Repository.Factory.GetRemoteAsync(
            new Uri(url), new FetchOptions { Transport = new Transport() }));

    [Test]
    public void CancelDiscovery() =>
        Assert.CatchAsync<OperationCanceledException>(() =>
            Repository.Factory.GetRemoteAsync(Url, ct: new CancellationToken(true)));

    [TestCase("0003")]
    [TestCase("ffff")]
    [TestCase("0010bad")]
    [TestCase("gggg")]
    public void RejectMalformedPacket(string packet) =>
        Assert.ThrowsAsync<InvalidDataException>(() => Repository.Factory.GetRemoteAsync(
            Url, new FetchOptions { Transport = new Transport { Reply = _ => packet } }));

    [Test]
    public void RejectLegacyProtocol() =>
        Assert.ThrowsAsync<NotSupportedException>(() => Repository.Factory.GetRemoteAsync(
            Url, new FetchOptions { Transport = new Transport { Reply = _ => Packet("# service=git-upload-pack") } }));
}
