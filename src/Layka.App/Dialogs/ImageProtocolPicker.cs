using Avalonia.Controls;
using Layka.App.AI;

namespace Layka.App.Dialogs;

/// <summary>Shared by the setup wizard and settings. Items represent wire protocols only.</summary>
internal sealed class ImageProtocolPicker
{
    internal static (string Name, string Url, ImageApiProvider Provider)[] Services =>
        new[] { (Locale.Language == "ru" ? "Совместимый с OpenAI" : "OpenAI-compatible", "", ImageApiProvider.OpenAiImages),
            (Locale.Language == "ru" ? "Совместимый с Gemini" : "Gemini-compatible", "", ImageApiProvider.Gemini),
            (Locale.Language == "ru" ? "Свой API" : "Custom API", "", ImageApiProvider.Automatic) }
            .Concat(ImageApiProviders.Services.Select(item => (item.Name, item.Address, item.InitialFormat))).ToArray();

    internal static int ServiceIndex((string Name, string Url, ImageApiProvider Provider)[] services,
        string? address, ImageApiProvider provider)
    {
        var service = ImageApiProviders.ServiceAt(address, provider);
        var index = Array.FindIndex(services, item => item.Url == service?.Address);
        if (index >= 0) return index;
        return Array.FindIndex(services, item => item.Url.Length == 0 && item.Provider ==
            (provider is ImageApiProvider.Gemini or ImageApiProvider.OpenAiImages ? provider : ImageApiProvider.Automatic));
    }

    internal ComboBox Control { get; }
    private ImageApiProtocol[] options = [];
    private bool refreshing;
    internal event Action<ImageApiProtocol>? Changed;

    internal ImageProtocolPicker(string name)
    {
        Control = new ComboBox { Name = name };
        Control.SelectionChanged += (_, _) =>
        {
            if (!refreshing && Control.SelectedIndex is >= 0 and var index && index < options.Length)
                Changed?.Invoke(options[index]);
        };
    }

    internal bool Refresh(string? address, ImageApiProvider provider, ImageApiProtocol selected)
    {
        var service = ImageApiProviders.ServiceAt(address, provider);
        if (service?.AlternateFormat != null && provider == ImageApiProvider.Gemini && selected == ImageApiProtocol.Automatic)
            selected = ImageApiProtocol.GenerateContent;
        var choices = ImageApiProviders.Protocols(service, provider);
        refreshing = true;
        try
        {
            if (!choices.SequenceEqual(options))
            {
                options = choices;
                Control.ItemsSource = options.Select(Label).ToArray();
            }
            Control.SelectedIndex = Math.Max(0, Array.IndexOf(options, selected));
            return options.Length > 1;
        }
        finally { refreshing = false; }
    }

    private static string Label(ImageApiProtocol protocol) => protocol switch
    {
        ImageApiProtocol.Images => "OpenAI Images",
        ImageApiProtocol.ChatCompletions => "OpenAI Chat Completions",
        ImageApiProtocol.GenerateContent => "Gemini generateContent",
        ImageApiProtocol.Interactions => "Gemini Interactions",
        _ => Locale.T("Auto")
    };
}
