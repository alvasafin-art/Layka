using System.Diagnostics;
using Layka.Editing;
using Layka.IO;
using Layka.IO.Psd;

namespace Layka.App;

public sealed partial class MainWindow
{
    private async Task SendToPhotoshop()
    {
        if (session is not { } target) return;
        try { await SendDocumentToPhotoshop(target, CancellationToken.None); ShowNote("Image sent to Photoshop."); }
        catch (Exception error) { ShowProblem(error.Message); }
    }

    internal async Task SendDocumentToPhotoshop(EditorSession target, CancellationToken cancellation, bool layers = false)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Photoshop exchange currently requires Windows.");
        if (target.IsInteracting || canvas.IsDragging) throw new InvalidOperationException("Finish the current edit before sending the image.");
        var helper = Path.Combine(AppContext.BaseDirectory, "scripts", "photoshop", "Exchange.ps1");
        if (!File.Exists(helper)) throw new FileNotFoundException("The Photoshop exchange helper is missing. Reinstall the complete Layka package.", helper);
        var outgoing = Directory.CreateDirectory(PhotoshopExchangeCache);
        if (PathUsesLink(outgoing)) throw new IOException("The Photoshop exchange cache must be a local folder without links.");
        var image = Path.Combine(outgoing.FullName, Guid.NewGuid().ToString("N") + (layers ? ".psd" : ".png"));
        var handedOff = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (layers)
            {
                var snapshot = target.CaptureProject();
                var conversions = PsdExport.Conversions(snapshot);
                await Task.Run(() => PsdExport.Save(snapshot, image, cancellation.ThrowIfCancellationRequested), cancellation);
                if (conversions.Count > 0) ShowNote("PSD appearance conversion: " + string.Join("; ", conversions.Select(c => c.LayerName + ": " + c.Message)));
            }
            else
            {
                using var flat = target.Flatten();
                await Task.Run(() => ImageFiles.Save(flat, image, ExportFormat.Png, 100, cancellationToken: cancellation), cancellation);
            }

            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", helper, "-Direction", "ToPhotoshop", "-ImagePath", image }) start.ArgumentList.Add(argument);
            cancellation.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Couldn't start the Photoshop exchange helper.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            // Once started, let the helper report whether it handed off the file. Killing
            // the process tree can kill Photoshop, and deleting the file can race its open.
            await process.WaitForExitAsync();
            handedOff = process.ExitCode == 0;
            if (!handedOff) throw new InvalidOperationException("Couldn't send the image to Photoshop: " + (await error).Trim());
            await output;
            try { File.WriteAllText(image + ".sent", ""); }
            catch (Exception markerError) when (markerError is IOException or UnauthorizedAccessException)
            { Trace.TraceWarning("Couldn't record completed Photoshop handoff: {0}", markerError.Message); }
        }
        finally
        {
            if (!handedOff)
            {
                try { File.Delete(image); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
