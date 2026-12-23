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

/// <summary>Remote discovery, publication and update safety.</summary>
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

    /// <summary>Read the default branch and both tag IDs using discovery alone.</summary>
    /// <param name="format">Advertised object format.</param>
    /// <param name="length">Hexadecimal ID length.</param>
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

    /// <summary>Invalid URLs must not reach the transport.</summary>
    /// <param name="url">Unsupported URL.</param>
    [TestCase("ssh://example.org/repo")]
    [TestCase("git://example.org/repo")]
    [TestCase("file:///tmp/repo")]
    [TestCase("https://user:password@example.org/repo")]
    [TestCase("https://example.org/repo?secret=abc")]
    public void RejectInvalidUrl(string url) =>
        Assert.ThrowsAsync<ArgumentException>(() => Repository.Factory.GetRemoteAsync(
            new Uri(url), new FetchOptions { Transport = new Transport() }));

    /// <summary>Cancel before sending the discovery request.</summary>
    [Test]
    public void CancelDiscovery() =>
        Assert.CatchAsync<OperationCanceledException>(() =>
            Repository.Factory.GetRemoteAsync(Url, ct: new CancellationToken(true)));

    /// <summary>Reject invalid lengths and incomplete data.</summary>
    /// <param name="packet">Malformed packet.</param>
    [TestCase("0003")]
    [TestCase("ffff")]
    [TestCase("0010bad")]
    [TestCase("gggg")]
    public void RejectMalformedPacket(string packet) =>
        Assert.ThrowsAsync<InvalidDataException>(() => Repository.Factory.GetRemoteAsync(
            Url, new FetchOptions { Transport = new Transport { Reply = _ => packet } }));

    /// <summary>Report legacy advertisements as unsupported.</summary>
    [Test]
    public void RejectLegacyProtocol() =>
        Assert.ThrowsAsync<NotSupportedException>(() => Repository.Factory.GetRemoteAsync(
            Url, new FetchOptions { Transport = new Transport { Reply = _ => Packet("# service=git-upload-pack") } }));

    /// <summary>Refuse reference names that cannot be safely stored.</summary>
    /// <param name="name">Untrusted branch name.</param>
    [TestCase("../outside")]
    [TestCase("topic/.git/config")]
    [TestCase("temp.lock")]
    [TestCase("nested//bad")]
    [TestCase("aux.txt")]
    [TestCase("evil\nref")]
    [TestCase("bad@{rev")]
    [TestCase("topic\\name")]
    public void RejectUnsafeBranch(string name) =>
        Assert.Throws<InvalidDataException>(() => GitPaths.CheckRef(name));

    /// <summary>Keep the unborn HEAD and create an index only on request.</summary>
    [Test]
    public async Task CloneEmptyRepository()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var options = new CloneOptions { Transfer = new FetchOptions { Transport = new Transport
            {
                Reply = r => r.Method == HttpMethod.Get ?
                    Packet("version 2") + Packet("ls-refs=unborn") + "0000" :
                    Packet("unborn HEAD symref-target:refs/heads/new") + "0000"
            }}};
            using var repository = await Repository.Factory.CloneStructureAsync(Url, root, options);
            Assert.That(repository.Head, Is.Null);
            Assert.That(File.ReadAllText(Path.Combine(root, ".git", "HEAD")), Is.EqualTo("ref: refs/heads/new\n"));
            Assert.That(repository.RemoteUrls["origin"], Is.EqualTo(Url.AbsoluteUri));
            Assert.ThrowsAsync<IOException>(() => Repository.Factory.ClonePrimitiveAsync(Url, root, options));
            options.Checkout = true;
            var child = Path.Combine(root, "empty");
            using var empty = await Repository.Factory.ClonePrimitiveAsync(Url, child, options);
            Assert.That(File.Exists(Path.Combine(child, ".git", "index")), Is.True);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    /// <summary>Remove private data after interruption.</summary>
    /// <param name="cancel">Use cancellation instead of a server error.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void InterruptedCloneIsNotPublished(bool cancel)
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        using var cts = new CancellationTokenSource();
        try
        {
            var id = new string('b', 40);
            var count = 0;
            string Reply(HttpRequestMessage request)
            {
                if (++count == 1)
                    return Packet("version 2") + Packet("ls-refs") + Packet("fetch") + "0000";
                if (count == 2)
                    return Packet(id + " HEAD symref-target:refs/heads/trunk") + Packet(id + " refs/heads/trunk") + "0000";
                if (cancel)
                    cts.Cancel();
                return Packet("packfile") + Packet("\x03 rejected") + "0000";
            }
            var options = new CloneOptions { Transfer = new FetchOptions { Transport = new Transport { Reply = Reply } } };
            Task Clone() => Repository.Factory.ClonePrimitiveAsync(Url, Path.Combine(parent, "repo"), options, cts.Token);
            if (cancel)
                Assert.CatchAsync<OperationCanceledException>(Clone);
            else
                Assert.ThrowsAsync<InvalidDataException>(Clone);
            Assert.That(Directory.GetFileSystemEntries(parent), Is.Empty);
        }
        finally
        {
            Directory.Delete(parent, true);
        }
    }

    /// <summary>Preserve existing references on aborted updates.</summary>
    /// <param name="scenario">Interruption or conflict to reproduce.</param>
    [TestCase("conflict")]
    [TestCase("lock")]
    [TestCase("rewind")]
    [TestCase("foreign")]
    [TestCase("broken")]
    [TestCase("cancel")]
    public async Task FetchProtectsExistingRefs(string scenario)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var git = Path.Combine(path, ".git");
        using var cts = new CancellationTokenSource();
        try
        {
            var initial = new CloneOptions { Transfer = new FetchOptions { Transport = new Transport
            {
                Reply = r => r.Method == HttpMethod.Get ?
                    Packet("version 2") + Packet("ls-refs=unborn") + "0000" :
                    Packet("unborn HEAD symref-target:refs/heads/trunk") + "0000"
            }}};
            using (await Repository.Factory.ClonePrimitiveAsync(Url, path, initial)) { }
            async Task<string> Git(string args) =>
                (await TestUtilities.RunGitCommandWithOutputAsync(path, args)).Trim();
            await Git("-c user.name=A -c user.email=a@example.org commit --allow-empty -qm One");
            var first = await Git("rev-parse HEAD");
            await Git("-c user.name=A -c user.email=a@example.org commit --allow-empty -qm Two");
            var second = await Git("rev-parse HEAD");
            var original = scenario == "rewind" ? second : first;
            var next = scenario == "rewind" ? first : second;
            if (scenario is "broken" or "cancel")
                next = new string('c', 40);
            await Git($"update-ref refs/remotes/origin/trunk {original}");
            var target = Path.Combine(git, "refs/remotes/origin/trunk");
            if (scenario == "lock")
                File.WriteAllText(target + ".lock", "busy");
            if (scenario == "foreign")
                File.Delete(Path.Combine(git, "gitreader-fetch"));
            var count = 0;
            string Reply(HttpRequestMessage request)
            {
                if (++count == 1)
                {
                    if (scenario == "conflict")
                        File.WriteAllText(target, second + "\n");
                    return Packet("version 2") + Packet("ls-refs") + Packet("fetch") + "0000";
                }
                if (count == 2)
                    return Packet(next + " refs/heads/trunk") + "0000";
                Assert.That(request.Content!.ReadAsStringAsync().Result, Does.Contain("have " + first));
                if (scenario == "cancel")
                    cts.Cancel();
                return Packet("packfile") + Packet("\u0001truncated") + "0000";
            }
            var options = new FetchOptions { Transport = new Transport { Reply = Reply } };
            Task Fetch() => Repository.Factory.FetchAsync(path, options, cts.Token);
            if (scenario == "foreign")
            {
                Assert.ThrowsAsync<NotSupportedException>(Fetch);
                Assert.That(count, Is.Zero);
            }
            else if (scenario == "cancel")
                Assert.CatchAsync<OperationCanceledException>(Fetch);
            else if (scenario == "broken")
                Assert.ThrowsAsync<InvalidDataException>(Fetch);
            else
                Assert.CatchAsync<IOException>(Fetch);
            Assert.That(await Git("rev-parse HEAD"), Is.EqualTo(second));
            Assert.That(await Git("rev-parse origin/trunk"), Is.EqualTo(scenario == "conflict" ? second : original));
            if (scenario == "lock")
                Assert.That(File.ReadAllText(target + ".lock"), Is.EqualTo("busy"));
            else
                Assert.That(File.Exists(target + ".lock"), Is.False);
            if (scenario == "rewind")
            {
                count = 0;
                options.AllowNonFastForward = true;
                await Fetch();
                Assert.That(await Git("rev-parse origin/trunk"), Is.EqualTo(first));
            }
        }
        finally
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
    }

    /// <summary>Protect Git metadata even when repository discovery would walk up to another root.</summary>
    [TestCase(".git")]
    [TestCase(".git/objects")]
    public void RejectMetadataDestination(string relative)
    {
        var parent = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var path = Path.Combine(parent.FullName, relative);
            var clone = new CloneOptions { Transfer = new FetchOptions { Transport = new Transport() } };
            Assert.ThrowsAsync<IOException>(() => Repository.Factory.CloneStructureAsync(Url, path, clone));
            Assert.That(parent.GetFileSystemInfos(), Is.Empty);
        }
        finally
        {
            parent.Delete(true);
        }
    }

    /// <summary>Credentials must never enter the plaintext transport.</summary>
    [Test]
    public void RequireHttpsForAuthorization()
    {
        var options = new FetchOptions
        {
            Transport = new Transport(),
            Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "secret")
        };
        Assert.ThrowsAsync<ArgumentException>(() =>
            Repository.Factory.GetRemoteAsync(new Uri("http://example.org/repo"), options));
    }

    /// <summary>Reject nonpositive history depths before making a request.</summary>
    [TestCase(0)]
    [TestCase(-1)]
    public void RejectInvalidDepth(int depth) =>
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.Factory.ClonePrimitiveAsync(
            Url, Path.GetTempPath(), new CloneOptions { Depth = depth }));

    /// <summary>Enforce the byte budget during reference discovery.</summary>
    [Test]
    public void LimitResponse()
    {
        var options = new FetchOptions
        {
            Transport = new Transport { Reply = _ => Packet("version 2") + Packet("ls-refs") + "0000" },
            MaxResponseBytes = 5
        };
        Assert.ThrowsAsync<InvalidDataException>(() => Repository.Factory.GetRemoteAsync(Url, options));
    }
}
