using Layka.App.Dialogs;
using Layka.IO;

namespace Layka.App;

public sealed partial class MainWindow
{
    private async Task ShowImageImportProblem(string path, string title, Exception error)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (!OperatingSystem.IsWindows() || error is not InvalidDataException || Layka.IO.ImageMagick.IsAvailable ||
            !(RawImporter.IsRaw(path) || SvgImporter.IsSvg(path) || extension is ".heic" or ".heif" or ".avif" or ".tif" or ".tiff"))
        {
            await Prompts.Alert(this, title, error.Message);
            return;
        }

#if BUNDLED_IMAGEMAGICK
        await Prompts.Alert(this, title, "The bundled image decoder could not load. Reinstall the complete Layka package or extract the entire Portable ZIP.");
#else
        var message = string.Format(Locale.T("Opening {0} requires ImageMagick 7 with support for this format. Install it in its default Program Files folder, restart Layka and reopen the file."),
            Path.GetFileName(path));
        if (await Prompts.Confirm(this, title, message, "Get ImageMagick"))
            UpdateNotice.OpenInBrowser("https://imagemagick.org/download/#windows");
#endif
    }
}
