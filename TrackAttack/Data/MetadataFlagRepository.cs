using Microsoft.Data.Sqlite;

namespace TrackAttack.Data;

/// <summary>Persists local files marked for metadata review.</summary>
public interface IMetadataFlagRepository
{
    /// <summary>Gets the paths currently marked for review.</summary>
    /// <returns>Fully qualified file paths.</returns>
    Task<IReadOnlySet<string>> GetFlaggedPathsAsync();

    /// <summary>Marks or clears the supplied local file paths as a single operation.</summary>
    /// <param name="paths">Fully qualified paths of the files to update.</param>
    /// <param name="flagged">Whether the files should be marked for review.</param>
    Task SetFlaggedAsync(IReadOnlyCollection<string> paths, bool flagged);
}

/// <summary>Stores metadata-review flags independently of quiz history.</summary>
public sealed class SQLiteMetadataFlagRepository : IMetadataFlagRepository
{
    private readonly string _connectionString;

    /// <summary>Creates a repository for the application's database.</summary>
    public SQLiteMetadataFlagRepository() : this(DatabaseInitializer.DatabasePath) { }

    /// <summary>Creates a repository for the specified initialized database.</summary>
    /// <param name="databasePath">The path to the application database.</param>
    public SQLiteMetadataFlagRepository(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(databasePath) }.ToString();
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<string>> GetFlaggedPathsAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT FilePath FROM MetadataReviewFlag;";
        using var reader = await command.ExecuteReaderAsync();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync())
            paths.Add(reader.GetString(0));
        return paths;
    }

    /// <inheritdoc />
    public async Task SetFlaggedAsync(IReadOnlyCollection<string> paths, bool flagged)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var normalized = paths.Select(path =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (!Path.IsPathFullyQualified(path))
                throw new ArgumentException("Metadata flags require fully qualified local file paths.", nameof(paths));
            return Path.GetFullPath(path);
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = flagged
            ? "INSERT OR IGNORE INTO MetadataReviewFlag (PathKey, FilePath) VALUES (@key, @path);"
            : "DELETE FROM MetadataReviewFlag WHERE PathKey = @key;";
        var key = command.Parameters.Add("@key", SqliteType.Text);
        var filePath = flagged ? command.Parameters.Add("@path", SqliteType.Text) : null;
        foreach (var path in normalized)
        {
            key.Value = path.ToUpperInvariant();
            if (filePath is not null)
                filePath.Value = path;
            await command.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }
}
