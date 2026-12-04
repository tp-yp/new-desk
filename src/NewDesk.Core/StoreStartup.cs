using System.Xml.Linq;

namespace NewDesk.Core;

/// <summary>A Store app's "start when I sign in" task, as its package declares it.</summary>
/// <param name="PackageFamilyName">The package's family name (stays the same across updates).</param>
/// <param name="AppId">The app inside the package that the task belongs to.</param>
/// <param name="TaskId">The task's id, as Windows keeps its on/off state under.</param>
/// <param name="DisplayName">The name the package gives the task (may be a resource reference).</param>
/// <param name="EnabledInManifest">Whether the package asks for it to be on by default.</param>
public sealed record StoreStartupTask(string PackageFamilyName, string AppId, string TaskId, string? DisplayName, bool EnabledInManifest)
{
    /// <summary>The app's id for starting it: family name, "!", app id.</summary>
    public string AppUserModelId => $"{PackageFamilyName}!{AppId}";

    /// <summary>The key NewDesk keeps the user's own choice under.</summary>
    public string Key => $"{PackageFamilyName}/{TaskId}";
}

/// <summary>
/// Store apps that start with the computer. Explorer starts them when it is the shell; when NewDesk is,
/// NewDesk does. The tasks come from each package's manifest; whether one is on comes from Windows' own
/// record of it (the same one Task Manager's Startup apps and Settings change), unless the user chose
/// otherwise in NewDesk's settings.
/// </summary>
public static class StoreStartup
{
    /// <summary>The startup tasks a package manifest declares (any manifest version's namespace).</summary>
    public static List<StoreStartupTask> FromManifest(string packageFamilyName, string manifestXml)
    {
        var tasks = new List<StoreStartupTask>();
        XDocument doc;
        try { doc = XDocument.Parse(manifestXml); }
        catch (System.Xml.XmlException) { return tasks; }

        foreach (var app in doc.Descendants().Where(e => e.Name.LocalName == "Application"))
        {
            var appId = (string?)app.Attribute("Id");
            if (string.IsNullOrEmpty(appId)) continue;
            foreach (var ext in app.Descendants().Where(e => e.Name.LocalName == "Extension"))
            {
                if (!string.Equals((string?)ext.Attribute("Category"), "windows.startupTask", StringComparison.OrdinalIgnoreCase)) continue;
                var task = ext.Elements().FirstOrDefault(e => e.Name.LocalName == "StartupTask");
                var taskId = (string?)task?.Attribute("TaskId");
                if (task is null || string.IsNullOrEmpty(taskId)) continue;
                var enabled = string.Equals((string?)task.Attribute("Enabled"), "true", StringComparison.OrdinalIgnoreCase);
                tasks.Add(new StoreStartupTask(packageFamilyName, appId, taskId, (string?)task.Attribute("DisplayName"), enabled));
            }
        }
        return tasks;
    }

    /// <summary>Windows' states of a startup task (StartupTaskState).</summary>
    public const int Disabled = 0, DisabledByUser = 1, Enabled = 2, DisabledByPolicy = 3, EnabledByPolicy = 4;

    /// <summary>
    /// Whether Windows would start the task. <paramref name="windowsState"/> is Windows' record (null when the
    /// task has none yet); <paramref name="appUsed"/> whether Windows keeps any data for the app at all (it does
    /// once the app ran). A task the package turns on by default counts only once the app was used, so apps
    /// that came with the computer and were never opened do not start by themselves.
    /// </summary>
    public static bool IsOnInWindows(int? windowsState, bool enabledInManifest, bool appUsed) => windowsState switch
    {
        Enabled or EnabledByPolicy => true,
        null => enabledInManifest && appUsed,
        _ => false,
    };

    /// <summary>Whether NewDesk starts it: the user's own choice in NewDesk first (policy always wins), else Windows'.</summary>
    public static bool ShouldStart(int? windowsState, bool enabledInManifest, bool appUsed, bool? userChoice) => windowsState switch
    {
        DisabledByPolicy => false,
        EnabledByPolicy => true,
        _ => userChoice ?? IsOnInWindows(windowsState, enabledInManifest, appUsed),
    };
}
