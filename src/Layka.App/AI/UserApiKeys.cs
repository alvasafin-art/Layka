using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Layka.App.AI;

/// <summary>Credentials are local to the OS user and the configured service address.</summary>
internal static class UserApiKeys
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> sessionKeys = new(StringComparer.Ordinal);

    internal static string? ReadSession(string target) => sessionKeys.GetValueOrDefault(target);

    internal static void WriteSession(string target, string? key)
    {
        if (key == null) sessionKeys.TryRemove(target, out _);
        else sessionKeys[target] = key;
    }

    internal static string Target(string provider, Uri endpoint) =>
        "Layka/" + provider + "/" + endpoint.AbsoluteUri.TrimEnd('/');

    internal static void Apply(IReadOnlyDictionary<string, string?> changes)
    {
        var previous = new Dictionary<string, string?>();
        try
        {
            foreach (var (target, value) in changes)
            {
                var old = UserApiKeys.Read(target);
                UserApiKeys.Write(target, value);
                previous[target] = old;
            }
            foreach (var target in changes.Keys) WriteSession(target, null);
        }
        catch
        {
            foreach (var (target, value) in previous)
            {
                try { Write(target, value); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception) { }
            }
            throw;
        }
    }

    private const int NotFound = 1168;
    private const uint Generic = 1, LocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string? TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint Size;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr data);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref Credential data, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr data);

    private static string UnixFile(string target) => Path.Combine(AppPaths.Config, "credentials",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target))));

    internal static string? Read(string target)
    {
        if (!OperatingSystem.IsWindows())
            return ReadAndMigrateUnix(UnixFile(target), () => SecretTool("lookup", target), key => Write(target, key));
        if (!CredReadW(target, Generic, 0, out var data))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new Win32Exception(error);
        }
        try
        {
            var value = Marshal.PtrToStructure<Credential>(data);
            return Marshal.PtrToStringUni(value.Blob, checked((int)value.Size / 2));
        }
        finally { CredFree(data); }
    }

    internal static string? ReadAndMigrateUnix(string legacyPath, Func<string?> lookup, Action<string> store)
    {
        try
        {
            if (lookup() is { } stored) return stored;
            if (!File.Exists(legacyPath)) return null;
            var legacy = File.ReadAllText(legacyPath);
            store(legacy);
            if (File.Exists(legacyPath)) File.Delete(legacyPath);
            return legacy;
        }
        catch (ApiKeyringUnavailableException)
        {
            return File.Exists(legacyPath) ? File.ReadAllText(legacyPath) : null;
        }
    }

    internal static void Write(string target, string? key)
    {
        if (!OperatingSystem.IsWindows())
        {
            _ = SecretTool(key == null ? "clear" : "store", target, key);
            var path = UnixFile(target);
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        if (key == null)
        {
            if (!CredDeleteW(target, Generic, 0))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != NotFound) throw new Win32Exception(error);
            }
            return;
        }
        var blob = Marshal.StringToCoTaskMemUni(key);
        try
        {
            var credential = new Credential { Type = Generic, TargetName = target, UserName = "Layka",
                Size = checked((uint)key.Length * 2), Blob = blob, Persist = LocalMachine };
            if (!CredWriteW(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    private static string? SecretTool(string action, string target, string? key = null)
    {
        if (!OperatingSystem.IsLinux()) throw new ApiKeyringUnavailableException();
        var info = new ProcessStartInfo("secret-tool")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add(action);
        if (key != null) info.ArgumentList.Add("--label=Layka API credential");
        info.ArgumentList.Add("application");
        info.ArgumentList.Add("Layka");
        info.ArgumentList.Add("account");
        info.ArgumentList.Add(target);
        try
        {
            using var process = Process.Start(info) ?? throw new ApiKeyringUnavailableException();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try
            {
                if (key != null) process.StandardInput.Write(key);
                process.StandardInput.Close();
                if (!process.WaitForExit(action == "lookup" ? 750 : 3000)) throw new ApiKeyringUnavailableException();
                if (process.ExitCode == 0) return output.GetAwaiter().GetResult().TrimEnd('\r', '\n');
                if (process.ExitCode == 1 && key == null && string.IsNullOrWhiteSpace(error.GetAwaiter().GetResult())) return null;
            }
            finally
            {
                if (!process.HasExited) process.Kill();
            }
        }
        catch (Exception error) when (error is IOException or Win32Exception) { throw new ApiKeyringUnavailableException(); }
        throw new ApiKeyringUnavailableException();
    }
}

internal sealed class ApiKeyringUnavailableException() :
    IOException("The system keyring is unavailable. Unlock it or use a session key.");
