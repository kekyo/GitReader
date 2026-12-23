////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Collections;
using GitReader.Internal;
using GitReader.IO;
using GitReader.Primitive;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Structures;

/// <summary>
/// Represents a Git commit object.
/// </summary>
public sealed class Commit :
    IEquatable<Commit>
{
    private readonly WeakReference rwr;
    private readonly ReadOnlyArray<Hash> parents;
    private readonly string message;
    private readonly Hash treeRoot;

    internal (StructuredRepository Repository, Hash Root) TreeSource =>
        (StructuredRepository.FromReference(this.rwr), this.treeRoot);

    private ReadOnlyArray<Branch>? branches;
    private ReadOnlyArray<Tag>? tags;

    /// <summary>
    /// The hash identifier of this commit.
    /// </summary>
    public readonly Hash Hash;

    /// <summary>
    /// The author of this commit.
    /// </summary>
    public readonly Signature Author;

    /// <summary>
    /// The committer of this commit.
    /// </summary>
    public readonly Signature Committer;

    internal Commit(
        WeakReference rwr,
        PrimitiveCommit commit)
    {
        this.rwr = rwr;
        this.parents = commit.Parents;
        this.treeRoot = commit.TreeRoot;

        this.Hash = commit.Hash;
        this.Author = commit.Author;
        this.Committer = commit.Committer;
        this.message = commit.Message;
    }

    /// <summary>
    /// Gets the first paragraph of the commit message as a single line.
    /// </summary>
    /// <remarks>
    /// Lines before the first blank line are joined with spaces, as in <c>git log --format=%s</c>.
    /// </remarks>
    public string Subject
    {
        get
        {
            Utilities.CrackGitMessage(this.message, out var subject, out _);
            return subject;
        }
    }

    /// <summary>
    /// Gets the body of the commit message (everything after the first blank line).
    /// </summary>
    /// <remarks>
    /// The body is empty if the message has no blank line, as in <c>git log --format=%b</c>.
    /// </remarks>
    public string Body
    {
        get
        {
            Utilities.CrackGitMessage(this.message, out _, out var body);
            return body;
        }
    }

    /// <summary>
    /// Gets the branches whose heads point to this commit.
    /// </summary>
    public ReadOnlyArray<Branch> Branches
    {
        get
        {
            if (this.branches == null)
            {
                // Concurrent readers may compute the same result.
                var repository = StructuredRepository.FromReference(this.rwr);
                this.branches = repository.Branches.Values.
                    Collect(branch => branch.Head.Equals(this.Hash) ? branch : null).
                    ToArray();
            }
            return this.branches;
        }
    }

    /// <summary>
    /// Gets the tags that point to this commit.
    /// </summary>
    public ReadOnlyArray<Tag> Tags
    {
        get
        {
            if (this.tags == null)
            {
                // Concurrent readers may compute the same result.
                var repository = StructuredRepository.FromReference(this.rwr);
                this.tags = repository.TagsByCommit[this.Hash].ToArray();
            }
            return this.tags;
        }
    }

    /// <summary>
    /// Determines whether the specified Commit is equal to the current Commit.
    /// </summary>
    /// <param name="rhs">The Commit to compare with the current Commit.</param>
    /// <returns>true if the specified Commit is equal to the current Commit; otherwise, false.</returns>
    public bool Equals(Commit rhs) =>
        rhs is { } &&
        this.Hash.Equals(rhs.Hash) &&
        this.treeRoot.Equals(rhs.treeRoot) &&
        this.Author.Equals(rhs.Author) &&
        this.Committer.Equals(rhs.Committer) &&
        this.parents.SequenceEqual(rhs.parents) &&
        this.message.Equals(rhs.message);

    bool IEquatable<Commit>.Equals(Commit? rhs) =>
        this.Equals(rhs!);

    /// <summary>
    /// Determines whether the specified object is equal to the current Commit.
    /// </summary>
    /// <param name="obj">The object to compare with the current Commit.</param>
    /// <returns>true if the specified object is equal to the current Commit; otherwise, false.</returns>
    public override bool Equals(object? obj) =>
        obj is Commit rhs && this.Equals(rhs);

    /// <summary>
    /// Returns the hash code for this instance.
    /// </summary>
    /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
    public override int GetHashCode()
    {
        unchecked
        {
            var hashCode = this.Hash.GetHashCode();
            hashCode = (hashCode * 397) ^ this.treeRoot.GetHashCode();
            hashCode = (hashCode * 397) ^ this.Author.GetHashCode();
            hashCode = (hashCode * 397) ^ this.Committer.GetHashCode();
            hashCode = (hashCode * 397) ^ this.message.GetHashCode();
            return this.parents.Aggregate(
                hashCode,
                (agg, v) =>
                {
                    unchecked
                    {
                        return (agg * 397) ^ v.GetHashCode();
                    }
                });
        }
    }

    /// <summary>
    /// Returns a string representation of the commit.
    /// </summary>
    /// <returns>A string representation of the commit.</returns>
    public override string ToString() =>
        $"{this.Hash}: {this.Author}: {this.Subject.Replace('\n', ' ')}";

    /// <summary>
    /// Gets the first parent of this commit.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The first parent, or null if this commit has no parents.</returns>
    /// <exception cref="InvalidOperationException">Reading the parent requires a repository that is no longer available.</exception>
    /// <exception cref="InvalidDataException">The first parent is missing or invalid.</exception>
    public async Task<Commit?> GetPrimaryParentCommitAsync(
        CancellationToken ct = default)
    {
        if (this.parents.Count == 0)
        {
            return null;
        }

        var repository = StructuredRepository.FromReference(this.rwr);

        var pc = await RepositoryAccessor.ReadCommitAsync(
            repository, this.parents[0], ct);
        return pc is { } ?
            new(this.rwr, pc!.Value) :
            throw new InvalidDataException(
                $"Could not find a commit: {this.parents[0]}");
    }

    /// <summary>
    /// Gets all parent commits of the specified commit.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of parent commits.</returns>
    /// <exception cref="InvalidOperationException">The repository is no longer available.</exception>
    /// <exception cref="InvalidDataException">A parent commit is missing or invalid.</exception>
    public Task<Commit[]> GetParentCommitsAsync(
        CancellationToken ct = default)
    {
        var repository = StructuredRepository.FromReference(this.rwr);

        return repository.concurrentScope.WhenAll(ct,
            this.parents.Select((async parent =>
            {
                var pc = await RepositoryAccessor.ReadCommitAsync(
                    repository, parent, ct);
                return pc is { } ?
                    new Commit(this.rwr, pc!.Value) :
                    throw new InvalidDataException(
                        $"Could not find a commit: {parent}");
            })));
    }

    /// <summary>
    /// Gets the tree root associated with the specified commit.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the tree root of the commit.</returns>
    /// <exception cref="InvalidOperationException">The repository is no longer available.</exception>
    /// <exception cref="InvalidDataException">A tree is missing or invalid.</exception>
    public async Task<TreeRoot> GetTreeRootAsync(
        CancellationToken ct = default)
    {
        var repository = StructuredRepository.FromReference(this.rwr);

        var rootTree = await RepositoryAccessor.ReadTreeAsync(
            repository, this.treeRoot, ct);

        // This is a rather aggressive algorithm that recursively and in parallel searches all entries
        // in the tree and builds all elements.
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        async ValueTask<TreeEntry[]> GetChildrenAsync(
            ReadOnlyArray<PrimitiveTreeEntry> entries, Tree parent) =>
#else
        async Task<TreeEntry[]> GetChildrenAsync(
            ReadOnlyArray<PrimitiveTreeEntry> entries, Tree parent) =>
#endif
            (await repository.concurrentScope.WhenAll(ct,
                entries.Select((async entry =>
                {
                    var modeFlags = (ModeFlags)((int)entry.Modes & 0x1ff);
                    switch (entry.SpecialModes)
                    {
                        case PrimitiveSpecialModes.Directory:
                            var tree = await RepositoryAccessor.ReadTreeAsync(
                                repository!, entry.Hash, ct);
                            var directory = new TreeDirectoryEntry(
                                entry.Hash, entry.Name, modeFlags, parent);
                            var children = await GetChildrenAsync(tree.Children, directory);
                            directory.SetChildren(children);
                            return (TreeEntry)directory;
                        case PrimitiveSpecialModes.Blob:
                        case PrimitiveSpecialModes.Tree: // 120000 is a symlink. Its blob contains the link target.
                            return new TreeBlobEntry(
                                this.rwr, entry.Hash, entry.Name, modeFlags, parent);
                        case PrimitiveSpecialModes.SubModule:
                            return new TreeSubModuleEntry(
                                this.rwr, entry.Hash, entry.Name, modeFlags, parent);
                        default:
                            // TODO:
                            return null!;
                    }
                })))).
            Where(entry => entry != null).
            ToArray();

        var treeRoot = new TreeRoot(rootTree.Hash, this.Hash);
        var children = await GetChildrenAsync(rootTree.Children, treeRoot);
        treeRoot.SetChildren(children);

        return treeRoot;
    }

    /// <summary>
    /// Gets the full commit message of the specified commit.
    /// </summary>
    /// <returns>The full commit message.</returns>
    public string GetMessage() =>
        this.message;

    /// <summary>
    /// Deconstructs a Commit into its component parts (with separate subject and body).
    /// </summary>
    /// <param name="hash">The commit hash.</param>
    /// <param name="author">The author signature.</param>
    /// <param name="committer">The committer signature.</param>
    /// <param name="subject">The first paragraph of the message as a single line.</param>
    /// <param name="body">The message after the first blank line, or an empty string.</param>
    /// <remarks>
    /// The subject and body correspond to <c>git log --format=%s</c> and <c>git log --format=%b</c>.
    /// </remarks>
    public void Deconstruct(
        out Hash hash,
        out Signature author,
        out Signature committer,
        out string subject,
        out string body)
    {
        hash = this.Hash;
        author = this.Author;
        committer = this.Committer;
        subject = this.Subject;
        body = this.Body;
    }

    /// <summary>
    /// Deconstructs a Commit into its component parts (with full message).
    /// </summary>
    /// <param name="hash">The commit hash.</param>
    /// <param name="author">The author signature.</param>
    /// <param name="committer">The committer signature.</param>
    /// <param name="message">The full commit message.</param>
    public void Deconstruct(
        out Hash hash,
        out Signature author,
        out Signature committer,
        out string message)
    {
        hash = this.Hash;
        author = this.Author;
        committer = this.Committer;
        message = this.message;
    }
}
