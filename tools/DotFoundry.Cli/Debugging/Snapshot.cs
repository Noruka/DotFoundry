using System.IO.Compression;
using System.Text.Json;

namespace DotFoundry.Cli.Debugging;

/// <summary>A recorded line of a <see cref="Snapshot"/>: a method in an assembly and its source position.</summary>
public sealed record SnapshotMethod(int Id, string Assembly, string Type, string Name);

/// <summary>
/// A <c>.dfsnap</c> file downloaded from an environment's Debug sessions page: a zip with <c>manifest.json</c>,
/// <c>methods.json</c> and <c>events.jsonl</c> (the format is in docs/debugging.md). Read-only.
/// </summary>
public sealed class Snapshot
{
    private Snapshot(JsonElement manifest, IReadOnlyDictionary<int, SnapshotMethod> methods, IReadOnlyList<JsonElement> events)
    {
        Manifest = manifest;
        Methods = methods;
        Events = events;
    }

    public JsonElement Manifest { get; }

    public IReadOnlyDictionary<int, SnapshotMethod> Methods { get; }

    /// <summary>Every event in recording order: <c>start</c>, <c>hit</c>, <c>exception</c>, <c>sql</c>, <c>end</c>.</summary>
    public IReadOnlyList<JsonElement> Events { get; }

    public string Environment => Text(Manifest, "environment") ?? string.Empty;

    public int Executions => Manifest.TryGetProperty("executions", out var value) ? value.GetInt32() : 0;

    public bool Truncated => Manifest.TryGetProperty("truncated", out var value) && value.GetBoolean();

    public static Snapshot Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public static Snapshot Read(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var manifest = Parse(zip, "manifest.json");
            if (!manifest.TryGetProperty("format", out var format) || format.GetInt32() != 1)
                throw new CliException(CliErrors.DebugFailed, Texts.T("This is not a snapshot this version can read."));
            var methods = new Dictionary<int, SnapshotMethod>();
            foreach (var method in Parse(zip, "methods.json").GetProperty("methods").EnumerateArray())
            {
                var id = method.GetProperty("id").GetInt32();
                methods[id] = new SnapshotMethod(id, Text(method, "assembly") ?? "", Text(method, "type") ?? "", Text(method, "name") ?? "");
            }
            var events = new List<JsonElement>();
            using (var reader = new StreamReader(Entry(zip, "events.jsonl").Open()))
            {
                while (reader.ReadLine() is { } line)
                    if (line.Length > 0) events.Add(JsonDocument.Parse(line).RootElement.Clone());
            }
            return new Snapshot(manifest, methods, events);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or KeyNotFoundException)
        {
            throw new CliException(CliErrors.DebugFailed, Texts.T("The snapshot cannot be read: {0}", ex.Message));
        }
    }

    public static string Kind(JsonElement e) => Text(e, "kind") ?? string.Empty;

    public static int Execution(JsonElement e) => e.TryGetProperty("exec", out var value) ? value.GetInt32() : 0;

    public static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement Parse(ZipArchive zip, string name)
    {
        using var stream = Entry(zip, name).Open();
        return JsonDocument.Parse(stream).RootElement.Clone();
    }

    private static ZipArchiveEntry Entry(ZipArchive zip, string name)
        => zip.GetEntry(name) ?? throw new CliException(CliErrors.DebugFailed, Texts.T("The snapshot has no {0}.", name));
}
