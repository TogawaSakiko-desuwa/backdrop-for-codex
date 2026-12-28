using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackdropForCodex.App.Services.Switching;

/// <summary>Versioned local sidecars use the same write and recovery rules as switching settings.</summary>
internal class LocalDocumentStore<T>(string path, int maxBytes, Action<T> validate) where T : class, new()
{
    private const int SchemaVersion = 1;
    private sealed record Document(int SchemaVersion, T Rules);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        MaxDepth = 8,
    };

    private readonly string _path = Path.GetFullPath(path);
    private bool _protected;

    internal bool IsProtected => _protected;

    public T Load() => ReadExisting().Rules;

    public void Save(T rules)
    {
        validate(rules);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, rules), Json);
        if (bytes.Length > maxBytes)
        {
            throw new InvalidDataException("The settings exceed the document size limit.");
        }

        // Validate even when this process has never called Load, and recheck the
        // previous bytes before publishing to avoid overwriting a concurrent edit.
        var previous = ReadExisting().Bytes;
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        CheckPath();
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }

            if (previous is null)
            {
                CheckPath();
                File.Move(temporary, _path);
            }
            else
            {
                if (!previous.AsSpan().SequenceEqual(ReadExisting().Bytes))
                {
                    throw new IOException("The settings changed while saving.");
                }

                File.Replace(temporary, _path, null);
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void Reset()
    {
        if (CheckPath())
        {
            File.Delete(_path);
        }

        _protected = false;
    }

    private (T Rules, byte[]? Bytes) ReadExisting()
    {
        if (_protected)
        {
            throw new InvalidDataException("Reset the protected settings before saving.");
        }

        if (!CheckPath())
        {
            return (new T(), null);
        }

        try
        {
            using var stream = File.OpenRead(_path);
            if (stream.Length <= 0 || stream.Length > maxBytes)
            {
                throw new InvalidDataException("Invalid settings document size.");
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var document = JsonSerializer.Deserialize<Document>(bytes, Json);
            if (document is not { SchemaVersion: SchemaVersion, Rules: not null })
            {
                throw new InvalidDataException("Unsupported settings document.");
            }

            validate(document.Rules);
            return (document.Rules, bytes);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            _protected = true;
            throw new InvalidDataException("The settings cannot be read safely.", error);
        }
    }

    private bool CheckPath()
    {
        var root = Path.GetPathRoot(_path)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
        {
            throw new UnauthorizedAccessException("The settings require local storage.");
        }

        // Walk down from the volume root. Do not inspect descendants of a junction.
        var current = root;
        foreach (var segment in _path[root.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new UnauthorizedAccessException("The settings path contains a link.");
                }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
        }

        return true;
    }
}
