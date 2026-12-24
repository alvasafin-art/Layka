using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Layka.App.AI;

internal static class KandinskySr
{
    internal const string Id = "kandinsky-imagesr";
    internal const string Weights = "kandinsky_image_sr_2.0_fp8.safetensors";
    private const string Pack = "ComfyUI-Kandinsky-Image-SR-2-0";
    private const string Revision = "0a086dc1ed60a0b4981563ee5c44a11f00f9b308";
    private const string Digest = "C66064F73B5466018EB09438AC231AF4EF60EC7268D6287563D5C86398E0830A";
    internal const string Repository = "https://github.com/visualbruno/" + Pack;

    internal static void Configure(JsonObject graph, int factor, int creativity)
    {
        var inputs = graph["upscale"]!["inputs"]!;
        inputs["upscale_factor"] = factor switch { 2 => "x2", 4 => "x4", _ => throw new ArgumentOutOfRangeException(nameof(factor)) };
        inputs["creativity"] = Math.Clamp(creativity, 0, 8);
    }

    // Called only after an explicit opt-in to the custom nodes. Never run pip,
    // replace an existing checkout or extract arbitrary archive paths.
    internal static async Task InstallNodes(LocalComfyInstallation server, CancellationToken token)
    {
        var parent = Path.Combine(server.Root, "custom_nodes");
        var destination = Path.Combine(parent, Pack);
        if (File.Exists(Path.Combine(destination, "nodes.py"))) return;
        using var client = new HttpClient { MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        var bytes = await client.GetByteArrayAsync($"https://codeload.github.com/visualbruno/{Pack}/zip/{Revision}", token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != Digest)
            throw new InvalidDataException("The Kandinsky node archive failed verification.");
        using var stream = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, Guid.NewGuid().ToString("N") + ".disabled");
        Directory.CreateDirectory(Path.Combine(stage, "kandinsky_sr"));
        try
        {
            foreach (var name in new[] { "LICENSE", "__init__.py", "nodes.py", "kandinsky_sr/__init__.py", "kandinsky_sr/model.py" })
            {
                var item = zip.GetEntry($"{Pack}-{Revision}/{name}") ?? throw new InvalidDataException(name);
                await using var input = item.Open();
                await using var output = File.Open(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write);
                await input.CopyToAsync(output, token);
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }
}
