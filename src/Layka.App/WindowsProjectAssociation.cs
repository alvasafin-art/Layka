using System.Runtime.Versioning;
using Microsoft.Win32;
using Layka.IO;

namespace Layka.App;

[SupportedOSPlatform("windows")]
internal static class WindowsProjectAssociation
{
    private const string Class = "Layka.Project";
    private const string Classes = @"Software\Classes\";
    private const string Command = @"\shell\open\command";

    internal static void Install()
    {
        try
        {
            using var extension = Registry.CurrentUser.CreateSubKey(Classes + ProjectFile.Extension);
            if (extension.GetValue("") is null) extension.SetValue("", Class);
            foreach (var suffix in new[] { ProjectFile.Extension, ProjectFile.LegacyExtension })
            {
                using var openWith = Registry.CurrentUser.CreateSubKey(Classes + suffix + @"\OpenWithProgids");
                openWith.SetValue(Class, "");
            }
            using var project = Registry.CurrentUser.CreateSubKey(Classes + Class);
            project.SetValue("", "Layka project");
            using var icon = project.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{Environment.ProcessPath}\",0");
            using var command = project.CreateSubKey(Command.TrimStart('\\'));
            command.SetValue("", OpenCommand);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            System.Diagnostics.Trace.TraceWarning("Project association: {0}", error.Message);
        }
    }

    internal static void Uninstall()
    {
        try
        {
            using (var command = Registry.CurrentUser.OpenSubKey(Classes + Class + Command))
                if (command?.GetValue("") as string != OpenCommand) return;
            Registry.CurrentUser.DeleteSubKeyTree(Classes + Class, throwOnMissingSubKey: false);
            using var extension = Registry.CurrentUser.OpenSubKey(Classes + ProjectFile.Extension, writable: true);
            if (extension?.GetValue("") as string == Class) extension.DeleteValue("", throwOnMissingValue: false);
            foreach (var suffix in new[] { ProjectFile.Extension, ProjectFile.LegacyExtension })
            {
                using var openWith = Registry.CurrentUser.OpenSubKey(Classes + suffix + @"\OpenWithProgids", writable: true);
                openWith?.DeleteValue(Class, throwOnMissingValue: false);
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            System.Diagnostics.Trace.TraceWarning("Project association: {0}", error.Message);
        }
    }

    private static string OpenCommand => $"\"{Environment.ProcessPath}\" \"%1\"";
}
