namespace BmsGateway.Cloud.Persistence.Secure;

internal static class PrivateFile
{
    /// <summary>
    /// Replaces a file in one step, so a crash or cancellation mid-write keeps the previous version intact.
    /// On Unix the file is readable and writable by its owner only; on Windows it inherits the folder's ACL.
    /// </summary>
    public static async Task WriteAsync(string path, byte[] contents, CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Options = FileOptions.Asynchronous
        };

        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        // Same folder as the target: a move is only atomic within one volume.
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";

        try
        {
            await using (var stream = new FileStream(tempPath, options))
            {
                await stream.WriteAsync(contents, ct);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            File.Delete(tempPath);
            throw;
        }
    }
}
