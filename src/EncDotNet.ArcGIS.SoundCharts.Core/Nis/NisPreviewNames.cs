namespace EncDotNet.SoundCharts.Nis;

/// <summary>
/// Names a NIS preview for the user: the geodatabase it reads and, for a
/// versioned one, the version, taken from the preview's key.
/// </summary>
public static class NisPreviewNames
{
    /// <summary>What separates a preview key's connection from its version.</summary>
    public const char VersionSeparator = '|';

    /// <summary>
    /// Gets a preview's key: the geodatabase's connection and, when it has
    /// one, its current version.
    /// </summary>
    /// <param name="connectionString">The geodatabase's connection string.</param>
    /// <param name="version">The current version, or <see langword="null"/> when the geodatabase isn't versioned.</param>
    /// <returns>The key.</returns>
    public static string Key(string connectionString, string? version)
    {
        ArgumentNullException.ThrowIfNull(connectionString);
        return string.IsNullOrEmpty(version) ? connectionString : connectionString + VersionSeparator + version;
    }

    /// <summary>
    /// Gets the name of the NIS a preview key names: the geodatabase's file
    /// name without its extension (or, for an enterprise geodatabase, its
    /// database or instance), followed by the version in parentheses when
    /// the key has one.
    /// </summary>
    /// <param name="key">A key from <see cref="Key"/>.</param>
    /// <returns>For example <c>TUTORIAL_NIS</c> or <c>production (sde.DEFAULT)</c>.</returns>
    public static string DisplayName(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var separator = key.LastIndexOf(VersionSeparator);
        var connection = separator < 0 ? key : key[..separator];
        var version = separator < 0 ? null : key[(separator + 1)..];

        var properties = Properties(connection);
        var name = properties.GetValueOrDefault("DATABASE") is { Length: > 0 } database
            ? FileNameWithoutExtension(database)
            : properties.GetValueOrDefault("INSTANCE") is { Length: > 0 } instance
                ? instance
                : connection.Trim();

        return string.IsNullOrEmpty(version) ? name : $"{name} ({version})";
    }

    private static Dictionary<string, string> Properties(string connection)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in connection.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                properties[part[..equals].Trim()] = part[(equals + 1)..].Trim();
            }
        }

        return properties;
    }

    /// <summary>
    /// The last segment of a Windows or POSIX path, without its extension
    /// (<see cref="System.IO.Path"/> splits only on the running platform's
    /// separators).
    /// </summary>
    private static string FileNameWithoutExtension(string path)
    {
        var name = path.TrimEnd('\\', '/');
        name = name[(name.LastIndexOfAny(['\\', '/']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }
}
