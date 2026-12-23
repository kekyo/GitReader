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

namespace GitReader;

/// <summary>
/// Formats dates using Git conventions.
/// </summary>
public static class RepositoryExtension
{
    /// <summary>
    /// Converts a DateTimeOffset to Git's standard date string format.
    /// </summary>
    /// <param name="date">The date to convert.</param>
    /// <returns>A string representation of the date in Git format.</returns>
    public static string ToGitDateString(
        this DateTimeOffset date) =>
        Utilities.ToGitDateString(date);

    /// <summary>
    /// Converts a DateTimeOffset to Git's ISO date string format.
    /// </summary>
    /// <param name="date">The date to convert.</param>
    /// <returns>A string representation of the date in ISO format.</returns>
    public static string ToGitIsoDateString(
        this DateTimeOffset date) =>
        Utilities.ToGitIsoDateString(date);

    /// <summary>
    /// Converts a DateTimeOffset to Git's raw date string format.
    /// </summary>
    /// <param name="date">The date to convert.</param>
    /// <returns>A string representation of the date in raw format.</returns>
    public static string ToGitRawDateString(
        this DateTimeOffset date) =>
        Utilities.ToGitRawDateString(date);
}
