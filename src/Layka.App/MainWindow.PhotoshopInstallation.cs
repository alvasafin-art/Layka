using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Layka.App.Dialogs;

namespace Layka.App;

public sealed partial class MainWindow
{
    private static readonly string[] PhotoshopScripts = ["Send-to-Layka.jsx", "Send-layers-to-Layka.jsx"];
    private static string PhotoshopExchangeCache => Path.Combine(AppPaths.Cache, "photoshop-outgoing");

    private async Task InstallPhotoshopScripts()
    {
        try
        {
            var source = Path.Combine(AppContext.BaseDirectory, "scripts", "photoshop");
            if (!File.Exists(Path.Combine(source, "Exchange.ps1")) || PhotoshopScripts.Any(file => !File.Exists(Path.Combine(source, file))))
                throw new InvalidDataException("The Photoshop exchange helper is missing. Reinstall the complete Layka package.");

            var adobe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Adobe");
            var folders = Directory.Exists(adobe) ? Directory.GetDirectories(adobe, "Adobe Photoshop*")
                .Where(folder => File.Exists(Path.Combine(folder, "Photoshop.exe")))
                .Select(folder => Path.Combine(folder, "Presets", "Scripts")).Where(Directory.Exists).OrderDescending().ToArray() : [];
            var browse = Locale.T("Choose a folder");
            var picker = new ComboBox
            {
                Name = "PhotoshopScriptVersion", MaxWidth = 430, ItemsSource = folders.Append(browse).ToArray(),
                SelectedIndex = 0
            };
            var description = new TextBlock
            {
                MaxWidth = 430, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = Locale.T("Choose the Photoshop version that should show the two Layka commands under File → Scripts.")
            };
            if (!await new DialogWindow("Install Photoshop scripts", Ui.Column(8, description, picker), "Continue").Ask(this)) return;
            var destination = picker.SelectedItem as string;
            if (destination == browse)
            {
                var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = Locale.T("Choose Photoshop’s Presets/Scripts folder"), AllowMultiple = false });
                destination = picked.FirstOrDefault()?.TryGetLocalPath();
            }
            if (destination == null) return;
            if (!await Prompts.Confirm(this, "Install Photoshop scripts",
                string.Format(Locale.T("Install Send-to-Layka and Send-layers-to-Layka in {0}?"), destination), "Install")) return;
            await Task.Run(() => CopyPhotoshopScripts(source, destination));
            await Prompts.Alert(this, "Install Photoshop scripts",
                "Restart Photoshop, then open File → Scripts to send the active image or its layers to Layka.");
        }
        catch (UnauthorizedAccessException)
        {
            await Prompts.Alert(this, "Install Photoshop scripts",
                "Photoshop’s Scripts folder is read-only for this account. In Photoshop, use File → Scripts → Browse and select the Layka script from the Layka installation.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            await Prompts.Alert(this, "Install Photoshop scripts", error.Message);
        }
    }

    internal static void CopyPhotoshopScripts(string source, string destination)
    {
        var scripts = new DirectoryInfo(destination);
        if (!scripts.Exists || !scripts.Name.Equals("Scripts", StringComparison.OrdinalIgnoreCase) ||
            scripts.Parent is not { } presets || !presets.Name.Equals("Presets", StringComparison.OrdinalIgnoreCase) ||
            presets.Parent is not { } photoshop || !File.Exists(Path.Combine(photoshop.FullName, "Photoshop.exe")) ||
            PathUsesLink(scripts))
            throw new InvalidDataException("Choose the Presets/Scripts folder inside a Photoshop installation.");

        var helper = new Uri(Path.GetFullPath(Path.Combine(source, "Exchange.ps1"))).AbsoluteUri;
        var literal = JsonSerializer.Serialize(helper);
        var files = PhotoshopScripts.Select(name =>
        {
            var path = Path.Combine(scripts.FullName, name);
            var script = File.ReadAllText(Path.Combine(source, name));
            var lines = script.Split('\n');
            var index = Array.FindIndex(lines, line => line.StartsWith("    var helper = new File(new File($.fileName).parent.", StringComparison.Ordinal));
            if (index < 0) throw new InvalidDataException("The Photoshop exchange helper is missing. Reinstall the complete Layka package.");
            lines[index] = $"    var helper = new File({literal});" + (lines[index].EndsWith('\r') ? "\r" : "");
            return (Path: path, Text: string.Join('\n', lines));
        }).ToArray();
        bool AlreadyInstalled(string path, string script)
        {
            if (!File.Exists(path)) return false;
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) || File.ReadAllText(path) != script)
                throw new IOException("A Layka script already exists in this Photoshop version. Move it to a backup folder before installing.");
            return true;
        }
        foreach (var (path, script) in files) AlreadyInstalled(path, script);

        var created = new List<string>();
        try
        {
            foreach (var (path, script) in files)
            {
                if (AlreadyInstalled(path, script)) continue;
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(path);
                using var writer = new StreamWriter(file, new UTF8Encoding(false));
                writer.Write(script);
            }
        }
        catch
        {
            foreach (var path in created)
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static bool PathUsesLink(DirectoryInfo directory)
    {
        for (DirectoryInfo? folder = directory; folder != null; folder = folder.Parent)
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        return false;
    }

    internal static void PrunePhotoshopExchange(string directory, DateTime now)
    {
        try
        {
            var folder = new DirectoryInfo(directory);
            if (!folder.Exists || PathUsesLink(folder)) return;
            foreach (var receipt in folder.EnumerateFiles("*.sent"))
            {
                if (receipt.Attributes.HasFlag(FileAttributes.ReparsePoint) || receipt.LastWriteTimeUtc > now.AddDays(-7)) continue;
                var name = Path.GetFileNameWithoutExtension(receipt.Name);
                if (Path.GetExtension(name) is not (".png" or ".psd") ||
                    !Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _)) continue;
                var path = Path.Combine(folder.FullName, name);
                try
                {
                    if (File.Exists(path))
                    {
                        var file = new FileInfo(path);
                        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.LastWriteTimeUtc > now.AddDays(-7)) continue;
                        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                        File.Delete(path);
                    }
                    receipt.Delete();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
