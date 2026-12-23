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
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Structures;

/// <summary>
/// Represents a Git tag reference.
/// </summary>
public sealed class Tag :
    IEquatable<Tag>, ICommitReference
{
    private readonly WeakReference rwr;
    private readonly Tag? annotationSource;
    private volatile Annotation? annotation;
    private AsyncLock? annotationLock;

    /// <summary>
    /// The hash of the tag object itself (for annotated tags). Null for lightweight tags.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public readonly Hash? TagHash;

    /// <summary>
    /// The type of the object that this tag points to.
    /// </summary>
    public readonly ObjectTypes Type;
    
    /// <summary>
    /// The hash of the object that this tag points to.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public readonly Hash ObjectHash;

    /// <summary>
    /// The name of the tag.
    /// </summary>
    public readonly string Name;

    /// <summary>
    /// Initializes a new instance of the Tag class.
    /// </summary>
    /// <param name="rwr">Weak reference to the repository.</param>
    /// <param name="tagHash">The hash of the tag object (for annotated tags).</param>
    /// <param name="type">The type of the object that this tag points to.</param>
    /// <param name="objectHash">The hash of the object that this tag points to.</param>
    /// <param name="name">The name of the tag.</param>
    /// <param name="annotationSource">The first reference to the same tag object, if any.</param>
    internal Tag(
        WeakReference rwr, Hash? tagHash, ObjectTypes type,
        Hash objectHash, string name, Tag? annotationSource = null)
    {
        this.rwr = rwr;
        this.annotationSource = annotationSource;
        this.TagHash = tagHash;
        this.Type = type;
        this.ObjectHash = objectHash;
        this.Name = name;
    }

    Hash ICommitReference.Hash =>
        this.ObjectHash;

    /// <summary>
    /// Gets a value indicating whether this tag has an annotation (i.e., it's an annotated tag).
    /// </summary>
    public bool HasAnnotation =>
        this.TagHash.HasValue;

    /// <summary>
    /// Determines whether the specified Tag is equal to the current Tag.
    /// </summary>
    /// <param name="rhs">The Tag to compare with the current Tag.</param>
    /// <returns>true if the specified Tag is equal to the current Tag; otherwise, false.</returns>
    public bool Equals(Tag rhs) =>
        rhs is { } &&
        this.TagHash.Equals(rhs.TagHash) &&
        this.Type.Equals(rhs.Type) &&
        this.ObjectHash.Equals(rhs.ObjectHash) &&
        this.Name.Equals(rhs.Name);

    bool IEquatable<Tag>.Equals(Tag? rhs) =>
        this.Equals(rhs!);

    /// <summary>
    /// Determines whether the specified object is equal to the current Tag.
    /// </summary>
    /// <param name="obj">The object to compare with the current Tag.</param>
    /// <returns>true if the specified object is equal to the current Tag; otherwise, false.</returns>
    public override bool Equals(object? obj) =>
        obj is Tag rhs && this.Equals(rhs);

    /// <summary>
    /// Returns the hash code for this instance.
    /// </summary>
    /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
    public override int GetHashCode()
    {
        unchecked
        {
            var hashCode = this.TagHash.GetHashCode();
            hashCode = (hashCode * 397) ^ this.Type.GetHashCode();
            hashCode = (hashCode * 397) ^ this.ObjectHash.GetHashCode();
            hashCode = (hashCode * 397) ^ this.Name.GetHashCode();
            return hashCode;
        }
    }

    /// <summary>
    /// Returns a string representation of the tag.
    /// </summary>
    /// <returns>A string representation of the tag.</returns>
    public override string ToString() =>
        $"{this.Name}: {this.Type}: {(this.ObjectHash is { } oh ? $" [{oh}]" : "")}";

    /// <summary>
    /// Gets the commit that the specified tag points to.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the commit that the tag points to.</returns>
    /// <exception cref="InvalidOperationException">The tag does not point to a commit or the repository is no longer available.</exception>
    /// <exception cref="InvalidDataException">The target commit is missing or invalid.</exception>
    public Task<Commit> GetCommitAsync(
        CancellationToken ct = default) =>
        this.Type switch
        {
            ObjectTypes.Commit => StructuredRepository.ReadRequiredCommitAsync(this.rwr, this.ObjectHash, ct),
            _ => throw new InvalidOperationException($"Could not get commit: Type={this.Type}"),
        };

    /// <summary>
    /// Reads the annotation on first access and caches it for later use.
    /// Keep the repository open until the first read completes.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the annotation of the tag.</returns>
    /// <exception cref="InvalidOperationException">The tag is lightweight or the repository was disposed before the first read.</exception>
    /// <exception cref="System.IO.InvalidDataException">The annotation object is missing or invalid.</exception>
    public async Task<Annotation> GetAnnotationAsync(
        CancellationToken ct = default)
    {
        var tag = this.annotationSource ?? this;
        if (tag.annotation is { } cached)
        {
            return cached;
        }
        if (tag.TagHash is not { } tagHash)
        {
            throw new InvalidOperationException($"Tag {tag.Name} does not have annotation.");
        }
        ct.ThrowIfCancellationRequested();
        var gate = tag.annotationLock;
        if (gate == null)
        {
            gate = new AsyncLock();
            gate = Interlocked.CompareExchange(ref tag.annotationLock, gate, null) ?? gate;
        }
        using var _ = await gate.LockAsync(ct);
        if (tag.annotation is { } loaded)
        {
            return loaded;
        }
        var repository = StructuredRepository.FromReference(tag.rwr);
        var t = await RepositoryAccessor.ReadTagAsync(repository, tagHash, tag.Name, ct);
        if (t is not { } value || value.Message == null)
        {
            throw new InvalidDataException($"Missing tag object: {tagHash} ({tag.Name})");
        }
        return tag.annotation = new Annotation(value.Tagger, value.Message);
    }

    /// <summary>
    /// Deconstructs a Tag into its component parts.
    /// </summary>
    /// <param name="tagHash">The tag object hash, or null for a lightweight tag.</param>
    /// <param name="type">The type of the object the tag points to.</param>
    /// <param name="objectHash">The hash of the object the tag points to.</param>
    /// <param name="name">The name of the tag.</param>
    public void Deconstruct(
        out Hash? tagHash,
        out ObjectTypes type,
        out Hash objectHash,
        out string name)
    {
        tagHash = this.TagHash;
        type = this.Type;
        objectHash = this.ObjectHash;
        name = this.Name;
    }
}

/// <summary>
/// Represents the annotation information for annotated Git tags.
/// </summary>
public sealed class Annotation : IEquatable<Annotation>
{
    /// <summary>
    /// The signature of the person who created the tag.
    /// </summary>
    public readonly Signature? Tagger;
    
    /// <summary>
    /// The tag message.
    /// </summary>
    public readonly string? Message;

    /// <summary>
    /// Initializes a new instance of the Annotation class.
    /// </summary>
    /// <param name="tagger">The signature of the person who created the tag.</param>
    /// <param name="message">The tag message.</param>
    internal Annotation(
        Signature? tagger, string? message)
    {
        this.Tagger = tagger;
        this.Message = message;
    }

    /// <summary>
    /// Determines whether the specified Annotation is equal to the current Annotation.
    /// </summary>
    /// <param name="rhs">The Annotation to compare with the current Annotation.</param>
    /// <returns>true if the specified Annotation is equal to the current Annotation; otherwise, false.</returns>
    public bool Equals(Annotation rhs) =>
        rhs is { } &&
        this.Tagger.Equals(rhs.Tagger) &&
        this.Message == rhs.Message;

    bool IEquatable<Annotation>.Equals(Annotation? rhs) =>
        this.Equals(rhs!);

    /// <summary>
    /// Determines whether the specified object is equal to the current Annotation.
    /// </summary>
    /// <param name="obj">The object to compare with the current Annotation.</param>
    /// <returns>true if the specified object is equal to the current Annotation; otherwise, false.</returns>
    public override bool Equals(object? obj) =>
        obj is Annotation rhs && this.Equals(rhs);

    /// <summary>
    /// Returns the hash code for this instance.
    /// </summary>
    /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
    public override int GetHashCode()
    {
        unchecked
        {
            var hashCode = this.Tagger.GetHashCode();
            hashCode = (hashCode * 397) ^ (this.Message?.GetHashCode() ?? 0);
            return hashCode;
        }
    }

    /// <summary>
    /// Returns a string representation of the annotation.
    /// </summary>
    /// <returns>A string representation of the annotation.</returns>
    public override string ToString() =>
        $"{this.Tagger}: {this.Message}";

    /// <summary>
    /// Deconstructs an Annotation into its component parts.
    /// </summary>
    /// <param name="tagger">The tagger signature.</param>
    /// <param name="message">The annotation message.</param>
    public void Deconstruct(
        out Signature? tagger,
        out string? message)
    {
        tagger = this.Tagger;
        message = this.Message;
    }
}
