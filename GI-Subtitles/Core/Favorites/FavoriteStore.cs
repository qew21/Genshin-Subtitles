using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace GI_Subtitles.Core.Favorites
{
    internal sealed class Dialogue
    {
        public string Game { get; }
        public string Source { get; }
        public string Target { get; }
        public string Original { get; }
        public string Translation { get; }
        public string Pair => Source + " → " + Target;
        public string CopyText => Original + Environment.NewLine + Translation;

        private static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) && value.IndexOf('\0') < 0;

        public static Dialogue Capture(string game, string source, string target, string original, string translation,
            Dialogue previous = null)
        {
            if (!Valid(game) || !Valid(source) || !Valid(target) || !Valid(original) || !Valid(translation)) return null;
            if (previous != null && previous.Game == game && previous.Source == source && previous.Target == target &&
                previous.Original == original && previous.Translation == translation) return previous;
            return new Dialogue(game, source, target, original, translation);
        }

        public Dialogue(string game, string source, string target, string original, string translation)
        {
            foreach (string value in new[] { game, source, target, original, translation })
                if (!Valid(value))
                    throw new ArgumentException("Incomplete dialogue.");
            Game = game;
            Source = source;
            Target = target;
            Original = original.Trim();
            Translation = translation.Trim();
        }
    }

    internal sealed class Favorite
    {
        public string Id { get; }
        public DateTime SavedUtc { get; }
        public DateTime LocalTime => SavedUtc.ToLocalTime();
        public Dialogue Text { get; }

        public Favorite(string id, DateTime savedUtc, Dialogue text)
        {
            Id = id;
            SavedUtc = savedUtc;
            Text = text;
        }

        public bool Matches(string query, string gameName)
        {
            string term = query?.Trim();
            if (string.IsNullOrEmpty(term)) return true;
            foreach (string field in new[] { Text.Original, Text.Translation, Text.Game, gameName, Text.Pair })
                if (field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }
    }

    // Windows 10+ supplies WinSQLite3. Use UTF-16 bound parameters for all game text.
    internal sealed class FavoriteStore
    {
        public static FavoriteStore Default { get; } = new FavoriteStore(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GI-Subtitles", "Favorites.sqlite3"));
        private readonly string _path;
        public event Action Changed;

        public FavoriteStore(string path) { _path = Path.GetFullPath(path); }

        public bool Add(Dialogue text)
        {
            bool added = Execute(@"INSERT OR IGNORE INTO favorites
                (id, saved, game, source, target, original, translation) VALUES (?, ?, ?, ?, ?, ?, ?)",
                null, Guid.NewGuid().ToString("N"), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                text.Game, text.Source, text.Target, text.Original, text.Translation);
            if (added) Changed?.Invoke();
            return added;
        }

        public void Remove(string id)
        {
            Execute("DELETE FROM favorites WHERE id = ?", null, id);
            Changed?.Invoke();
        }

        public List<Favorite> Read()
        {
            var items = new List<Favorite>();
            Execute(@"SELECT id, saved, game, source, target, original, translation
                      FROM favorites ORDER BY saved DESC, rowid DESC", stmt =>
            {
                string Col(int index) => Marshal.PtrToStringUni(sqlite3_column_text16(stmt, index));
                items.Add(new Favorite(Col(0), DateTime.ParseExact(Col(1), "O",
                    CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    new Dialogue(Col(2), Col(3), Col(4), Col(5), Col(6))));
            });
            return items;
        }

        private bool Execute(string sql, Action<IntPtr> row, params string[] values)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            IntPtr db = IntPtr.Zero;
            void Check(int result)
            {
                if (result == 0) return;
                string error = db == IntPtr.Zero ? "Cannot open database" : Marshal.PtrToStringUni(sqlite3_errmsg16(db));
                throw new IOException($"{_path}: SQLite {result} ({error})");
            }

            void Run(string command, Action<IntPtr> read, params string[] args)
            {
                IntPtr stmt = IntPtr.Zero;
                try
                {
                    Check(sqlite3_prepare16_v2(db, command, -1, out stmt, IntPtr.Zero));
                    for (int i = 0; i < args.Length; i++)
                        Check(sqlite3_bind_text16(stmt, i + 1, args[i], -1, new IntPtr(-1)));
                    int status;
                    while ((status = sqlite3_step(stmt)) == 100) read(stmt);
                    if (status != 101) Check(status);
                }
                finally
                {
                    if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
                }
            }

            try
            {
                Check(sqlite3_open16(_path, out db));
                Check(sqlite3_busy_timeout(db, 500));
                Run(@"CREATE TABLE IF NOT EXISTS favorites (
                    id TEXT PRIMARY KEY, saved TEXT NOT NULL, game TEXT NOT NULL, source TEXT NOT NULL,
                    target TEXT NOT NULL, original TEXT NOT NULL, translation TEXT NOT NULL,
                    UNIQUE(game, source, target, original, translation))", null);
                Run(sql, row, values);
                return sqlite3_changes(db) > 0;
            }
            finally
            {
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
        }

        private const string Library = "winsqlite3.dll";
        [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int sqlite3_open16(string path, out IntPtr db);
        [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int bytes, out IntPtr stmt, IntPtr tail);
        [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int sqlite3_bind_text16(IntPtr stmt, int index, string text, int bytes, IntPtr destructor);
        [DllImport(Library)] private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
        [DllImport(Library)] private static extern IntPtr sqlite3_column_text16(IntPtr stmt, int index);
        [DllImport(Library)] private static extern IntPtr sqlite3_errmsg16(IntPtr db);
        [DllImport(Library)] private static extern int sqlite3_changes(IntPtr db);
        [DllImport(Library)] private static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Library)] private static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Library)] private static extern int sqlite3_close(IntPtr db);
    }
}
