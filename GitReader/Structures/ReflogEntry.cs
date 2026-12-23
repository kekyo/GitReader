////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Internal;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Structures;

/// <summary>
/// Records a reference update and the commits before and after it.
/// </summary>
public sealed class ReflogEntry :
    IEquatable<ReflogEntry>
{
    private readonly WeakReference rwr;

    /// <summary>The new commit ID.</summary>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public readonly Hash Commit;

    /// <summary>The previous commit ID, or the zero ID for a new reference.</summary>
    public readonly Hash OldCommit;

    /// <summary>The identity and timestamp recorded for the update.</summary>
    public readonly Signature Committer;

    /// <summary>The message recorded for the update.</summary>
    public readonly string Message;

    internal ReflogEntry(
        WeakReference rwr,
        Hash commit, Hash oldCommit, Signature committer,
        string message)
    {
        this.rwr = rwr;
        this.Commit = commit;
        this.OldCommit = oldCommit;
        this.Committer = committer;
        this.Message = message;
    }

    /// <summary>Compares the commit IDs, committer and message of two entries.</summary>
    /// <param name="rhs">The other entry.</param>
    /// <returns>True if both entries describe the same update.</returns>
    public bool Equals(ReflogEntry rhs) =>
        rhs is { } &&
        (object.ReferenceEquals(this, rhs) ||
            (this.Commit.Equals(rhs.Commit) &&
             this.OldCommit.Equals(rhs.OldCommit) &&
             this.Committer.Equals(rhs.Committer) &&
             this.Message.Equals(rhs.Message)));

    bool IEquatable<ReflogEntry>.Equals(ReflogEntry? rhs) =>
        this.Equals(rhs!);

    /// <inheritdoc/>
    public override bool Equals(object? obj) =>
        obj is ReflogEntry rhs && this.Equals(rhs);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        unchecked
        {
            var hashCode = this.Commit.GetHashCode();
            hashCode = (hashCode * 397) ^ this.OldCommit.GetHashCode();
            hashCode = (hashCode * 397) ^ this.Committer.GetHashCode();
            hashCode = (hashCode * 397) ^ this.Message.GetHashCode();
            return hashCode;
        }
    }

    private async Task<Commit> GetCommitAsync(Hash hash, CancellationToken ct)
    {
        var repository = StructuredRepository.FromReference(this.rwr);
        var commit = await RepositoryAccessor.ReadCommitAsync(repository, hash, ct);
        return new(this.rwr, commit!.Value);
    }

    /// <summary>
    /// Gets the current commit from the specified reflog entry.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the current commit of the reflog entry.</returns>
    /// <exception cref="InvalidOperationException">The repository is unavailable or the commit is missing.</exception>
    /// <exception cref="System.IO.InvalidDataException">The object is not a valid commit.</exception>
    public Task<Commit> GetCurrentCommitAsync(
        CancellationToken ct = default) =>
        this.GetCommitAsync(this.Commit, ct);

    /// <summary>
    /// Gets the old commit from the specified reflog entry.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the old commit of the reflog entry.</returns>
    /// <exception cref="InvalidOperationException">The repository is unavailable or the commit is missing.</exception>
    /// <exception cref="System.IO.InvalidDataException">The object is not a valid commit.</exception>
    public Task<Commit> GetOldCommitAsync(
        CancellationToken ct = default) =>
        this.GetCommitAsync(this.OldCommit, ct);
}
