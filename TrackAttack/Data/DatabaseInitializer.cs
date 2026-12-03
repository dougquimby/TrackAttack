using Microsoft.Data.Sqlite;
using TrackAttack.Settings;

namespace TrackAttack.Data;

/// <summary>Creates and migrates the local quiz history database.</summary>
public static class DatabaseInitializer
{
    /// <summary>Gets the path to the user history database.</summary>
    public static string DatabasePath => Path.Combine(AppDataPaths.DirectoryPath, "history.db");

    /// <summary>Creates the database and applies required schema migrations.</summary>
    public static void Initialize() => Initialize(DatabasePath);

    /// <summary>Creates a history database at the supplied path and applies required schema migrations.</summary>
    /// <param name="databasePath">The path to the history database.</param>
    public static void Initialize(string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        connection.Open();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS QuizHistory (
                Id              INTEGER PRIMARY KEY AUTOINCREMENT,
                Date            TEXT    NOT NULL,
                SourceType      TEXT    NOT NULL,
                SourceDirectory TEXT    NOT NULL,
                TotalSongs      INTEGER NOT NULL,
                CorrectCount    INTEGER NOT NULL,
                Percentage      REAL    NOT NULL,
                DurationSeconds REAL    NOT NULL,
                ConfigJson      TEXT    NOT NULL,
                MulligansUsed   INTEGER,
                ExtendersUsed   INTEGER,
                HintsUsed       INTEGER,
                ClipRerollsUsed INTEGER,
                ProfileName     TEXT    NOT NULL DEFAULT 'Default',
                CooperativeGuestNamesJson TEXT,
                HeadToHeadResultJson TEXT
            );
            CREATE TABLE IF NOT EXISTS QuizSongResult (
                Id            INTEGER PRIMARY KEY AUTOINCREMENT,
                QuizHistoryId INTEGER NOT NULL REFERENCES QuizHistory(Id),
                SongTitle     TEXT    NOT NULL,
                SongArtist    TEXT    NOT NULL,
                SongAlbum     TEXT,
                SongPath      TEXT    NOT NULL DEFAULT '',
                SongYear      INTEGER,
                SongGenre     TEXT,
                IsCorrect     INTEGER NOT NULL,
                UserGuess     TEXT,
                ArtistGuess   TEXT,
                ArtistCorrect INTEGER NOT NULL DEFAULT 0,
                PowerPenalty  REAL    NOT NULL DEFAULT 0,
                QuickGuessBonusAwarded INTEGER NOT NULL DEFAULT 0,
                StarPowerBonusAwarded INTEGER NOT NULL DEFAULT 0,
                MulliganSongsJson TEXT
            );
            CREATE TABLE IF NOT EXISTS MetadataReviewFlag (
                PathKey TEXT PRIMARY KEY NOT NULL,
                FilePath TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        using var columnsCmd = connection.CreateCommand();
        columnsCmd.CommandText = "PRAGMA table_info(QuizSongResult);";
        var hasArtistGuess = false;
        var hasArtistCorrect = false;
        var hasSongPath = false;
        var hasPowerPenalty = false;
        var hasMulliganSongs = false;
        var hasQuickGuessBonus = false;
        var hasStarPowerBonus = false;
        using (var reader = columnsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var columnName = reader.GetString(1);
                hasArtistGuess |= string.Equals(columnName, "ArtistGuess", StringComparison.OrdinalIgnoreCase);
                hasArtistCorrect |= string.Equals(columnName, "ArtistCorrect", StringComparison.OrdinalIgnoreCase);
                hasSongPath |= string.Equals(columnName, "SongPath", StringComparison.OrdinalIgnoreCase);
                hasPowerPenalty |= string.Equals(columnName, "PowerPenalty", StringComparison.OrdinalIgnoreCase);
                hasMulliganSongs |= string.Equals(columnName, "MulliganSongsJson", StringComparison.OrdinalIgnoreCase);
                hasQuickGuessBonus |= string.Equals(columnName, "QuickGuessBonusAwarded", StringComparison.OrdinalIgnoreCase);
                hasStarPowerBonus |= string.Equals(columnName, "StarPowerBonusAwarded", StringComparison.OrdinalIgnoreCase);
            }

        }

        var historyColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var historyColumnsCmd = connection.CreateCommand())
        {
            historyColumnsCmd.CommandText = "PRAGMA table_info(QuizHistory);";
            using var reader = historyColumnsCmd.ExecuteReader();
            while (reader.Read())
                historyColumns.Add(reader.GetString(1));
        }

        using (var alterCmd = connection.CreateCommand())
        {
            if (!hasArtistGuess)
            {
                alterCmd.CommandText = "ALTER TABLE QuizSongResult ADD COLUMN ArtistGuess TEXT;";
                alterCmd.ExecuteNonQuery();
            }
            if (!hasArtistCorrect)
            {
                alterCmd.CommandText = "ALTER TABLE QuizSongResult ADD COLUMN ArtistCorrect INTEGER NOT NULL DEFAULT 0;";
                alterCmd.ExecuteNonQuery();
            }
            if (!hasSongPath)
            {
                alterCmd.CommandText = "ALTER TABLE QuizSongResult ADD COLUMN SongPath TEXT NOT NULL DEFAULT '';";
                alterCmd.ExecuteNonQuery();
            }
            if (!hasPowerPenalty)
            {
                alterCmd.CommandText = "ALTER TABLE QuizSongResult ADD COLUMN PowerPenalty REAL NOT NULL DEFAULT 0;";
                alterCmd.ExecuteNonQuery();
            }
            if (!hasMulliganSongs)
            {
                alterCmd.CommandText = "ALTER TABLE QuizSongResult ADD COLUMN MulliganSongsJson TEXT;";
                alterCmd.ExecuteNonQuery();
            }
            if (!hasQuickGuessBonus)
            {
                alterCmd.CommandText = "ALTER TABLE QuizSongResult ADD COLUMN QuickGuessBonusAwarded INTEGER NOT NULL DEFAULT 0;";
                alterCmd.ExecuteNonQuery();
            }
            if (!hasStarPowerBonus)
            {
                alterCmd.CommandText = "ALTER TABLE QuizSongResult ADD COLUMN StarPowerBonusAwarded INTEGER NOT NULL DEFAULT 0;";
                alterCmd.ExecuteNonQuery();
            }
            if (!historyColumns.Contains("MulligansUsed"))
            {
                alterCmd.CommandText = "ALTER TABLE QuizHistory ADD COLUMN MulligansUsed INTEGER;";
                alterCmd.ExecuteNonQuery();
            }
            if (!historyColumns.Contains("ExtendersUsed"))
            {
                alterCmd.CommandText = "ALTER TABLE QuizHistory ADD COLUMN ExtendersUsed INTEGER;";
                alterCmd.ExecuteNonQuery();
            }
            if (!historyColumns.Contains("HintsUsed"))
            {
                alterCmd.CommandText = "ALTER TABLE QuizHistory ADD COLUMN HintsUsed INTEGER;";
                alterCmd.ExecuteNonQuery();
            }
            if (!historyColumns.Contains("ClipRerollsUsed"))
            {
                alterCmd.CommandText = "ALTER TABLE QuizHistory ADD COLUMN ClipRerollsUsed INTEGER;";
                alterCmd.ExecuteNonQuery();
            }
            if (!historyColumns.Contains("ProfileName"))
            {
                alterCmd.CommandText = "ALTER TABLE QuizHistory ADD COLUMN ProfileName TEXT NOT NULL DEFAULT 'Default';";
                alterCmd.ExecuteNonQuery();
            }
            if (!historyColumns.Contains("CooperativeGuestNamesJson"))
            {
                alterCmd.CommandText = "ALTER TABLE QuizHistory ADD COLUMN CooperativeGuestNamesJson TEXT;";
                alterCmd.ExecuteNonQuery();
            }
            if (!historyColumns.Contains("HeadToHeadResultJson"))
            {
                alterCmd.CommandText = "ALTER TABLE QuizHistory ADD COLUMN HeadToHeadResultJson TEXT;";
                alterCmd.ExecuteNonQuery();
            }
        }
    }

}
