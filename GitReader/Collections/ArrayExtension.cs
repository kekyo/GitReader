////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

namespace GitReader.Collections;

/// <summary>
/// Provides a read-only view of an array.
/// </summary>
public static class ArrayExtension
{
    /// <summary>
    /// Converts an array to a ReadOnlyArray.
    /// </summary>
    /// <typeparam name="TValue">The type of elements in the array.</typeparam>
    /// <param name="array">The array to convert.</param>
    /// <returns>A ReadOnlyArray wrapping the original array.</returns>
    public static ReadOnlyArray<TValue> AsReadOnly<TValue>(
        this TValue[] array) =>
        new(array);
}
