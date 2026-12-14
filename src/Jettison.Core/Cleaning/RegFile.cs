using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace Jettison.Core.Cleaning;

/// <summary>Writes registry keys in the .reg format of regedit, so a backup can also be restored without this app.</summary>
public static class RegFile
{
    private const string Header = "Windows Registry Editor Version 5.00\r\n";

    /// <summary>The whole key, or one value of it.</summary>
    public static string Export(RegistryKey key, string? valueName = null)
    {
        var text = new StringBuilder(Header);
        if (valueName is null) WriteKey(key, text);
        else
        {
            text.Append($"\r\n[{key.Name}]\r\n");
            WriteValue(key, valueName, text);
        }
        return text.ToString();
    }

    private static void WriteKey(RegistryKey key, StringBuilder text)
    {
        text.Append($"\r\n[{key.Name}]\r\n");
        foreach (string name in key.GetValueNames()) WriteValue(key, name, text);
        foreach (string name in key.GetSubKeyNames())
        {
            // A part that cannot be read cannot be backed up: let the caller keep the key.
            using var sub = key.OpenSubKey(name) ?? throw new IOException($"The registry key {key.Name}\\{name} cannot be read.");
            WriteKey(sub, text);
        }
    }

    private static void WriteValue(RegistryKey key, string name, StringBuilder text)
    {
        var kind = key.GetValueKind(name);
        object value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
            ?? throw new IOException($"The registry value {name} in {key.Name} cannot be read.");
        text.Append(name.Length == 0 ? "@=" : $"\"{Escape(name)}\"=");
        text.Append((kind, value) switch
        {
            (RegistryValueKind.String, string s) when !s.Any(char.IsControl) => $"\"{Escape(s)}\"",
            (RegistryValueKind.String, string s) => Hex("hex(1)", Encoding.Unicode.GetBytes(s + "\0")),
            (RegistryValueKind.ExpandString, string s) => Hex("hex(2)", Encoding.Unicode.GetBytes(s + "\0")),
            (RegistryValueKind.MultiString, string[] m) => Hex("hex(7)", Encoding.Unicode.GetBytes(string.Concat(m.Select(x => x + "\0")) + "\0")),
            (RegistryValueKind.DWord, int d) => $"dword:{d:x8}",
            (RegistryValueKind.QWord, long q) => Hex("hex(b)", BitConverter.GetBytes(q)),
            (RegistryValueKind.None, byte[] b) => Hex("hex(0)", b),
            (_, byte[] b) => Hex("hex", b),
            _ => throw new IOException($"The registry value {name} in {key.Name} has a type that cannot be backed up."),
        });
        text.Append("\r\n");
    }

    private static string Escape(string s) => s.Replace(@"\", @"\\").Replace("\"", "\\\"");

    private static string Hex(string prefix, byte[] data) =>
        prefix + ":" + string.Join(',', data.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));

    public static void Save(string file, string content) => File.WriteAllText(file, content, Encoding.Unicode);

    /// <summary>Imports a .reg file with Windows' own reg.exe.</summary>
    public static async Task ImportAsync(string file)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), ["import", file])
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        string error = await process.StandardError.ReadToEndAsync();
        await output;
        await process.WaitForExitAsync();
        // reg.exe also writes its success message to stderr.
        if (process.ExitCode != 0) throw new IOException($"Windows could not import the registry backup: {error.Trim()}");
    }
}
