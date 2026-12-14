using Microsoft.Win32;

namespace ProjectTabs
{
    internal static class FolderDefaults
    {
        private const string Verb = "ProjectTabs.OpenFolder";
        private const string Previous = "PreviousDefaultVerb";

        internal static void Remember(RegistryKey action, string value)
        {
            // Prefix distinguishes an absent override from an explicitly empty value.
            action.SetValue(Previous, value == null ? "-" : "+" + value);
        }

        internal static void Restore(RegistryKey shell)
        {
            // Leave a later choice made by the user or another application alone.
            if (!Equals(shell.GetValue(""), Verb)) return;
            string saved;
            using (var action = shell.OpenSubKey(Verb))
                saved = action == null ? null : action.GetValue(Previous) as string;
            if (saved != null && saved.StartsWith("+", System.StringComparison.Ordinal))
                shell.SetValue("", saved.Substring(1));
            else
                shell.DeleteValue("", false);
        }
    }
}
