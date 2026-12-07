using System.Windows.Controls;
using NewDesk.Platform;

namespace NewDesk.Shell;

/// <summary>Puts the items of an item's Windows menu (other programs' commands) into a NewDesk menu.</summary>
internal static class ShellMenuItems
{
    /// <summary>Verbs this menu already has in its own words, so Windows' copies of them are left out.</summary>
    public static readonly HashSet<string> OwnVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opennew", "openas", "cut", "copy", "paste", "delete", "rename", "properties", "copyaspath", "link",
    };

    /// <summary>Adds the entries (dropping ours and empty sub-menus); returns how many were added.</summary>
    public static int Fill(ItemCollection target, IReadOnlyList<NewDesk.Platform.ShellMenuEntry> entries, NewDesk.Platform.ShellMenu shellMenu, bool top)
    {
        var start = target.Count;
        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                // No separators at the start, at the end, or two in a row.
                if (target.Count > start && target[^1] is not Separator) target.Add(new Separator());
                continue;
            }
            var text = Clean(entry.Text);
            if (text.Length == 0 || (entry.Verb is { } verb && OwnVerbs.Contains(verb))) continue;
            if (entry.Children.Count > 0)
            {
                // "Open with" is already in this menu.
                if (top && entry.Children.Any(c => c.Verb is { } v && v.Equals("openas", StringComparison.OrdinalIgnoreCase))) continue;
                var parent = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = entry.Enabled };
                if (Fill(parent.Items, entry.Children, shellMenu, top: false) == 0) continue;
                target.Add(parent);
                continue;
            }
            // A sub-menu that could not be read has no command of its own.
            if (entry.Id is < 1 or > 0x7FFF) continue;
            var picked = entry;
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = entry.Enabled };
            item.Click += (_, _) =>
            {
                Popups.AllowAnyForeground();
                shellMenu.Invoke(picked);
            };
            target.Add(item);
        }
        while (target.Count > start && target[^1] is Separator) target.RemoveAt(target.Count - 1);
        return target.Count - start;
    }

    /// <summary>Menu text without its keyboard marks ("&amp;Scan" shows as "Scan", "&amp;&amp;" as "&amp;").</summary>
    public static string Clean(string text)
    {
        var tab = text.IndexOf('\t');
        if (tab >= 0) text = text[..tab];
        return text.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&").Trim();
    }

}
