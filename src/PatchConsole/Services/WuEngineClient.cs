using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace PatchConsole.Services;

public sealed class EngineEvent
{
    public string Type { get; set; } = "";
    public string Level { get; set; } = "Info";
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public string Computer { get; set; } = "";
    public string Kb { get; set; } = "";
    public string Title { get; set; } = "";
    public string Reboot { get; set; } = "";
    public string Severity { get; set; } = "";
    public string Released { get; set; } = "";
    public string UpdateId { get; set; } = "";
    public string Source { get; set; } = "";
    public string Status { get; set; } = "";
    public string Line { get; set; } = "";
    public int Revision { get; set; }
    public int Count { get; set; }
    public int Percent { get; set; }
    public int Result { get; set; }
    public int Hresult { get; set; }
    public long SizeBytes { get; set; }
    public bool PendingReboot { get; set; }
    public bool Success { get; set; }
    public bool Downloaded { get; set; }
}

public sealed class WuEngineClient
{
    private readonly string _scriptPath;

    public WuEngineClient()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PatchConsole");
        Directory.CreateDirectory(root);
        _scriptPath = Path.Combine(root, "WuEngine.ps1");
        ExtractEngine(_scriptPath);
    }

    public string ScriptPath => _scriptPath;

    public async Task RunAsync(string action, string computer, string? requestPath, Action<EngineEvent> onEvent, CancellationToken cancellationToken, string? userName = null, string? password = null)
    {
        var args = new StringBuilder();
        args.Append("-NoProfile -ExecutionPolicy Bypass -File \"").Append(_scriptPath).Append('"');
        args.Append(" -Action ").Append(action);
        args.Append(" -Computer \"").Append(computer.Replace("\"", "")).Append('"');
        if (!string.IsNullOrWhiteSpace(requestPath))
        {
            args.Append(" -RequestPath \"").Append(requestPath).Append('"');
        }
        var sendPassword = !string.IsNullOrWhiteSpace(userName);
        if (sendPassword)
        {
            args.Append(" -UserName \"").Append(userName!.Replace("\"", "")).Append("\" -PasswordStdin");
        }

        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = args.ToString(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = sendPassword,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stderr = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) stderr.AppendLine(e.Data);
        };

        if (!process.Start()) throw new InvalidOperationException("Windows PowerShell could not be started.");
        if (sendPassword)
        {
            await process.StandardInput.WriteLineAsync(password ?? "");
            process.StandardInput.Close();
        }
        process.BeginErrorReadLine();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) break;
            if (!line.StartsWith("@@", StringComparison.Ordinal)) continue;
            var parsed = Parse(line[2..]);
            if (parsed is not null) onEvent(parsed);
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0 && stderr.Length > 0)
        {
            onEvent(new EngineEvent
            {
                Type = "error",
                Computer = computer,
                Message = stderr.ToString().Trim()
            });
        }
    }

    private static EngineEvent? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return new EngineEvent
            {
                Type = ReadString(root, "type"),
                Level = ReadString(root, "level", "Info"),
                Code = ReadString(root, "code"),
                Message = ReadString(root, "message"),
                Computer = ReadString(root, "computer"),
                Kb = ReadString(root, "kb"),
                Title = ReadString(root, "title"),
                Reboot = ReadBoolOrText(root, "reboot"),
                Severity = ReadString(root, "severity"),
                Released = ReadString(root, "released"),
                UpdateId = ReadString(root, "updateId"),
                Source = ReadString(root, "source"),
                Status = ReadString(root, "status"),
                Line = ReadString(root, "line"),
                Revision = ReadInt(root, "revision"),
                Count = ReadInt(root, "count"),
                Percent = ReadInt(root, "percent"),
                Result = ReadInt(root, "result"),
                Hresult = ReadInt(root, "hresult"),
                SizeBytes = ReadLong(root, "sizeBytes"),
                PendingReboot = ReadBool(root, "pendingReboot"),
                Success = ReadBool(root, "success"),
                Downloaded = ReadBool(root, "downloaded")
            };
        }
        catch
        {
            return null;
        }
    }

    private static string ReadString(JsonElement root, string name, string fallback = "")
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;

    private static int ReadInt(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;

    private static long ReadLong(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

    private static bool ReadBool(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False && value.GetBoolean();

    private static string ReadBoolOrText(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.True => "Yes",
            JsonValueKind.False => "No",
            JsonValueKind.String => value.GetString() ?? "",
            _ => ""
        };
    }

    private static void ExtractEngine(string destination)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("WuEngine.ps1", StringComparison.OrdinalIgnoreCase));
        if (name is null) throw new InvalidOperationException("The update engine script is missing from the application.");
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("The update engine script could not be read.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = reader.ReadToEnd();
        File.WriteAllText(destination, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
