using Layka.AI;

namespace Layka.App.AI;

internal static class GenerativeFillPrompt
{
    internal static string Compose(AiTaskRequest request, string target, bool references)
    {
        var instruction = request.BlackEditRegion
            ? AiPromptDefaults.Expand
            : "Treat a short description as the desired content. Continue connected details across the edit boundary and blend with the surrounding surfaces, lighting and texture. Where possible, fit new standalone objects fully in the edit. Avoid accidental cropping, borders or a separate backdrop unless requested.";
        var guidance = request.Prompt.Trim();
        return string.Join("\n\n", new[]
        {
            "Edit the first image and return its full view with the same framing and proportions.",
            request.BlackEditRegion || guidance.Length == 0 ? "" : "Requested edit: " + guidance,
            request.AdditionalPrompt.Trim(),
            !request.BlackEditRegion && request.AdditionalPrompt.Trim().Length > 0
                ? "Follow explicit edit instructions if they override appearance guidance." : "",
            target, instruction,
            references ? "Use the attached reference images for visual guidance." : ""
        }.Where(part => part.Length > 0));
    }
}
