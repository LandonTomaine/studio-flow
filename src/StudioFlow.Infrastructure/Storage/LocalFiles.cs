using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StudioFlow.Application.Projects;
using StudioFlow.Application.Projects.RegisterProject;

namespace StudioFlow.Infrastructure.Storage;

public sealed class LocalFiles
{
    public string Root { get; }
    public LocalFiles(string? root = null)
    {
        var selected = root ?? Environment.GetEnvironmentVariable("STUDIOFLOW_DATA");
        Root = string.IsNullOrWhiteSpace(selected)
            ? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StudioFlow")
            : Path.GetFullPath(selected);
        Directory.CreateDirectory(Root);
    }

    public string PathFor(string relative) => Under(Root, relative);
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Under(string root, string relative)
    {
        if (!Path.IsPathFullyQualified(root) || !RegisterProject.SafeRelative(relative))
        {
            throw new FlowException("Use an absolute checkout path and safe repository-relative paths.");
        }

        var current = Path.GetFullPath(root);
        foreach (var part in relative.Split('/', '\\'))
        {
            current = Path.Combine(current, part);
            if ((Directory.Exists(current) || File.Exists(current)) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new FlowException($"Refusing to follow a linked configuration or artifact at {part}.");
            }
        }
        return current;
    }

    public static string ReadText(string path)
    {
        try
        {
            // Readers of the old snapshot must not block an atomic replacement on Windows.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 2_000_000)
            {
                throw new FlowException($"{Path.GetFileName(path)} is too large to preview.");
            }

            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FlowException($"Missing {Path.GetFileName(path)}.") { MissingFile = Path.GetFileName(path) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new FlowException($"Cannot read {Path.GetFileName(path)} as UTF-8. Check access and the file contents.");
        }
    }

    public static T Read<T>(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(ReadText(path), Json)
                ?? throw new FlowException($"Empty {Path.GetFileName(path)}.");
        }
        catch (JsonException e)
        {
            throw new FlowException($"Invalid {Path.GetFileName(path)} at {e.Path ?? "root"}. Check the schema and required fields.");
        }
    }

    public static T? Optional<T>(string path) where T : class => File.Exists(path) ? Read<T>(path) : null;

    public static void Write<T>(string path, T data, bool overwrite = true)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data, Json);
                stream.WriteByte((byte)'\n');
                stream.Flush(true);
            }
            ReplaceWithRetry(temporary, path, overwrite, static () => Thread.Sleep(75));
        }
        catch (IOException e) when (IsSharingViolation(e))
        {
            throw new FlowException($"Another process kept {Path.GetFileName(path)} open. Close it and resume the run.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FlowException($"Cannot save {Path.GetFileName(path)}. Close anything holding the file open, then check write access and disk space.");
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    internal static void ReplaceWithRetry(string temporary, string path, bool overwrite, Action retryDelay)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite);
                return;
            }
            catch (Exception e) when (attempt < 8 && (IsSharingViolation(e) ||
                OperatingSystem.IsWindows() && overwrite && File.Exists(path) &&
                e is UnauthorizedAccessException && (e.HResult & 0xffff) == 5))
            {
                // Windows can report access denied for an open file. Retry just the rename.
                retryDelay();
            }
        }
    }

    private static bool IsSharingViolation(Exception e) =>
        OperatingSystem.IsWindows() && (e.HResult & 0xffff) is 32 or 33;
}
