namespace NarrationFoundry.Core;

/// <summary>The list of projects opened or saved lately: full paths, newest first, each only once.</summary>
public static class RecentProjects
{
    public const int Maximum = 10;

    /// <summary>Puts a project at the top of the list. Files that have gone stay listed, in case their drive comes back.</summary>
    public static void Add(List<string> recent, string path)
    {
        string full = Path.GetFullPath(path);
        recent.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, full);
        if (recent.Count > Maximum) recent.RemoveRange(Maximum, recent.Count - Maximum);
    }

    /// <summary>
    /// The list as read from the settings file, tidied. Settings from before there was a list have only
    /// <paramref name="lastProject"/>, which then starts it.
    /// </summary>
    public static List<string> Restore(IReadOnlyList<string?>? saved, string? lastProject)
    {
        List<string> recent = [];
        foreach (string? path in (saved is { Count: > 0 } ? saved : [lastProject]).Reverse())
            if (!string.IsNullOrWhiteSpace(path)) Add(recent, path);
        return recent;
    }
}
