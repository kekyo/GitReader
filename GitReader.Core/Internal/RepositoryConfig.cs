////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.IO;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal sealed class RepositoryConfig
{
    private readonly Dictionary<string, string?> format = new();
    private readonly Dictionary<string, string> remotes = new();
    private const string Version = "core.repositoryformatversion";

    // Format negotiation uses the repository's own config, including for submodules.
    // Collect the settings first: the extensions section can precede core.
    public static async Task ReadAsync(Repository repository, CancellationToken ct)
    {
        var path = repository.fileSystem.Combine(repository.GitPath, "config");
        using var stream = await repository.fileSystem.OpenAsync(path, false, ct);
        var reader = new AsyncTextReader(stream);
        var config = new RepositoryConfig();
        var section = string.Empty;
        string? remote = null;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            ct.ThrowIfCancellationRequested();
            line = line.TrimStart('\ufeff', ' ', '\t');
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                var end = line.LastIndexOf(']');
                if (end <= 1)
                {
                    throw new InvalidDataException("Invalid Git configuration section.");
                }

                var header = line.Substring(1, end - 1).Trim();
                var quote = header.IndexOf('"');
                section = header.ToLowerInvariant();
                remote = quote >= 0 && section.Substring(0, quote).Trim() == "remote" ?
                    ParseValue(header.Substring(quote)) : null;
                line = line.Substring(end + 1).TrimStart();
            }
            if (line.Length == 0 || line[0] == '#' || line[0] == ';')
            {
                continue;
            }

            var separator = line.IndexOf('=');
            var key = (separator < 0 ? line : line.Substring(0, separator)).Trim().ToLowerInvariant();
            if (remote != null && key == "url" && separator >= 0)
            {
                if (!config.remotes.ContainsKey(remote))
                {
                    config.remotes.Add(remote, ParseValue(line.Substring(separator + 1)));
                }
            }
            else if (section == "extensions" || (section == "core" && key == "repositoryformatversion"))
            {
                var name = section + "." + key;
                var value = separator < 0 ? null : ParseValue(line.Substring(separator + 1));
                if (config.format.TryGetValue(name, out var previous) && value != previous)
                {
                    throw new InvalidDataException($"Conflicting values for {name}.");
                }
                config.format[name] = value;
            }
        }

        config.Validate();
        repository.remoteUrls = config.remotes;
    }

    private static string ParseValue(string text)
    {
        var value = new StringBuilder();
        var quoted = false;
        var length = 0;
        text = text.TrimStart();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!quoted && (c == '#' || c == ';'))
            {
                break;
            }
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (c == '\\')
            {
                if (++i == text.Length)
                {
                    throw new InvalidDataException("Incomplete escape in Git configuration.");
                }
                c = text[i] switch
                {
                    'n' => '\n',
                    't' => '\t',
                    'b' => '\b',
                    '"' => '"',
                    '\\' => '\\',
                    _ => throw new InvalidDataException("Invalid escape in Git configuration."),
                };
            }
            value.Append(c);
            if (quoted || !char.IsWhiteSpace(c))
            {
                length = value.Length;
            }
        }
        if (quoted)
        {
            throw new InvalidDataException("Unterminated quote in Git configuration.");
        }
        return value.ToString(0, length);
    }

    private void Validate()
    {
        var version = 0;
        if (format.TryGetValue(Version, out var text))
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out version) || version < 0)
            {
                throw new InvalidDataException($"Invalid {Version}: {text}");
            }
            if (version > 1)
            {
                throw new NotSupportedException($"Unsupported {Version}: {text}");
            }
        }

        foreach (var setting in format)
        {
            var key = setting.Key;
            var value = setting.Value;
            switch (key)
            {
                case Version:
                case "extensions.noop":
                case "extensions.preciousobjects":
                case "extensions.worktreeconfig":
                case "extensions.partialclone":
                    continue;
                case "extensions.objectformat":
                case "extensions.refstorage":
                case "extensions.compatobjectformat":
                case "extensions.objectstorage":
                case "extensions.relativeworktrees":
                case "extensions.submodulepathconfig":
                case "extensions.noop-v1":
                    if (version != 1)
                    {
                        throw new InvalidDataException($"{key} requires {Version} = 1.");
                    }
                    break;
                default:
                    // Version 0 ignores unknown extensions.
                    if (version == 0)
                    {
                        continue;
                    }
                    break;
            }

            if (key == "extensions.noop-v1" ||
                key == "extensions.objectformat" && value == "sha1" ||
                key == "extensions.refstorage" && value == "files")
            {
                continue;
            }
            if ((key == "extensions.objectformat" || key == "extensions.refstorage") &&
                string.IsNullOrEmpty(value))
            {
                throw new InvalidDataException($"Missing value for {key}.");
            }
            throw new NotSupportedException($"Unsupported {key}: {value ?? "(unset)"}");
        }
    }
}
