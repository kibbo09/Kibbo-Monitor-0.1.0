using System.Security;
using System.Text;
using Microsoft.Win32;

namespace KibboMonitor.Hardware.Gaming;

public sealed record SteamGame(string Name, string Directory);

public static class SteamLibrary
{
    public static IReadOnlyList<SteamGame> ReadInstalledGames(IEnumerable<string> installationPaths,
        CancellationToken cancellationToken)
    {
        var libraryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var installation in installationPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LocalPath(installation) is not { } root)
                continue;
            libraryPaths.Add(root);
            var metadata = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            foreach (var entry in ReadProperties(metadata))
            {
                if ((entry.Depth == 2 && entry.Key.Equals("path", StringComparison.OrdinalIgnoreCase) ||
                    entry.Depth == 1 && entry.Key.All(char.IsAsciiDigit)) &&
                    LocalPath(entry.Value) is { } library)
                    libraryPaths.Add(library);
            }
        }

        var games = new Dictionary<string, SteamGame>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraryPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps))
                continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf").Take(4096))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entries = ReadProperties(file).Where(entry => entry.Depth == 1).ToArray();
                    var directory = Lookup(entries, "installdir");
                    var name = Lookup(entries, "name");
                    if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(name) ||
                        directory.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || directory is "." or "..")
                        continue;

                    var gameDirectory = Path.Combine(steamApps, "common", directory);
                    if (Directory.Exists(gameDirectory))
                        games.TryAdd(gameDirectory, new(name.Trim(), Path.TrimEndingDirectorySeparator(gameDirectory)));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                // An offline or inaccessible Steam library does not prevent checking the others.
            }
        }
        return games.Values.OrderByDescending(game => game.Directory.Length).ToArray();
    }

    internal static IEnumerable<string> FindSteamRoots()
    {
        var roots = new List<string>();
        try
        {
            using var user = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (user?.GetValue("SteamPath") is string steam)
                roots.Add(steam);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }

        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var install = machine.OpenSubKey(@"Software\Valve\Steam");
            if (install?.GetValue("InstallPath") is string steam)
                roots.Add(steam);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFiles))
            roots.Add(Path.Combine(programFiles, "Steam"));
        return roots;
    }

    public static SteamGame? MatchExecutable(string path, IReadOnlyList<SteamGame> games)
    {
        var full = LocalPath(path);
        if (full is null || IsLauncher(Path.GetFileNameWithoutExtension(full)))
            return null;

        foreach (var game in games)
        {
            if (!full.StartsWith(game.Directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = full[(game.Directory.Length + 1)..].Split(Path.DirectorySeparatorChar);
            if (!parts.Any(IsLauncher))
                return game;
        }

        return null;
    }

    internal static bool IsLauncher(string name) =>
        name.Equals("steam", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("steamservice", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("setup", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("updater", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("uninstall", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("redist", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("_CommonRedist", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("launch", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("crashreport", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("crashhandler", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("easyanticheat", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("battleye", StringComparison.OrdinalIgnoreCase);

    private static string? LocalPath(string value)
    {
        if (!Path.IsPathFullyQualified(value))
            return null;
        try
        {
            var path = Path.GetFullPath(value);
            // Use only local drive-letter paths. Reading Steam metadata never probes a UNC server.
            return Path.GetPathRoot(path) is { Length: 3 } ? Path.TrimEndingDirectorySeparator(path) : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static string? Lookup(Property[] entries, string key) =>
        entries.FirstOrDefault(entry => entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    private static IReadOnlyList<Property> ReadProperties(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > 8 * 1024 * 1024)
                return [];

            using var reader = new StreamReader(file);
            return ReadPropertiesFromText(reader.ReadToEnd());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return [];
        }
    }

    private static IReadOnlyList<Property> ReadPropertiesFromText(string text)
    {
        var reader = new VdfReader(text);
        var entries = new List<Property>();
        var depth = 0;
        while (reader.Next() is { } token)
        {
            if (token.Brace == '}')
            {
                depth--;
                if (depth < 0)
                    return [];
                continue;
            }

            if (token.Brace == '{' || reader.Next() is not { } value)
                return [];
            if (value.Brace == '{')
                depth++;
            else if (value.Brace == '}')
                return [];
            else
                entries.Add(new Property(depth, token.Text, value.Text));
        }

        return depth == 0 ? entries : [];
    }

    private readonly record struct Property(int Depth, string Key, string Value);
    private readonly record struct Token(string Text, char Brace = '\0');

    private sealed class VdfReader(string text)
    {
        private int position;

        public Token? Next()
        {
            while (position < text.Length)
            {
                if (char.IsWhiteSpace(text[position]))
                {
                    position++;
                    continue;
                }

                if (!text.AsSpan(position).StartsWith("//", StringComparison.Ordinal))
                    break;
                while (position < text.Length && text[position] != '\n')
                    position++;
            }

            if (position == text.Length)
                return null;

            var first = text[position++];
            if (first is '{' or '}')
                return new("", first);
            if (first != '"')
            {
                var start = position - 1;
                while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}'))
                    position++;
                return new(text[start..position]);
            }

            var value = new StringBuilder();
            while (position < text.Length)
            {
                var character = text[position++];
                if (character == '"')
                    return new(value.ToString());
                if (character == '\\' && position < text.Length && text[position] is '"' or '\\')
                    character = text[position++];
                value.Append(character);
            }

            return null;
        }
    }
}
