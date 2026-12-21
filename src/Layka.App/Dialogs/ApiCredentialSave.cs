using System.ComponentModel;
using Avalonia.Controls;
using Layka.App.AI;

namespace Layka.App.Dialogs;

internal static class ApiCredentialSave
{
    internal static async Task<bool> ConfirmAsync(Window owner, IReadOnlyDictionary<string, string?> changes)
    {
        if (!Settings.Persist || changes.Count == 0) return true;
        try
        {
            await Task.Run(() => UserApiKeys.Apply(changes));
            return true;
        }
        catch (Exception error) when (changes.Values.All(value => value != null) &&
            error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            if (!await Prompts.Confirm(owner, "System keyring unavailable",
                    Locale.T("Use the new API keys until Layka closes? To save them for the next launch, unlock the system keyring and save again."),
                    Locale.T("Use for this session"))) return false;
            foreach (var (target, key) in changes) UserApiKeys.WriteSession(target, key);
            return true;
        }
    }
}
