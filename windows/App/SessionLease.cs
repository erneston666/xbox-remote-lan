using System.IO;
using System.Security.Cryptography;
using System.Text;
using XboxRemoteLAN.Core;

namespace XboxRemoteLAN;

// Keep an encrypted cleanup record if the process or network disappears.
internal sealed class SessionLease(string filename, FileStream handle) : IDisposable
{
    private static readonly string Folder = Path.Combine(XboxAccount.DataDirectory, "PendingSessions");

    public static bool HasPending
    {
        get
        {
            try { return Directory.Exists(Folder) && Directory.EnumerateFiles(Folder, "*.lease").Any(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public static async Task<SessionLease> CreateAsync(Uri origin, string path)
    {
        Directory.CreateDirectory(Folder);
        string name = Path.Combine(Folder, $"{Guid.NewGuid():N}.lease");
        var stream = new FileStream(name, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, true);
        try
        {
            byte[] data = Encoding.UTF8.GetBytes($"{origin.AbsoluteUri}\n{path}");
            byte[] encrypted = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
            await stream.WriteAsync(encrypted);
            stream.Flush(flushToDisk: true);
            return new SessionLease(name, stream);
        }
        catch
        {
            await stream.DisposeAsync();
            File.Delete(name);
            throw;
        }
    }

    public static async Task RecoverAsync(Uri origin, Func<string, CancellationToken, Task> delete,
        CancellationToken cancellation)
    {
        if (!Directory.Exists(Folder))
            return;
        string[] records;
        try { records = Directory.GetFiles(Folder, "*.lease"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Xbox cleanup records could not be read.");
            return;
        }
        foreach (string name in records.OrderByDescending(File.GetLastWriteTimeUtc).Take(4))
        {
            cancellation.ThrowIfCancellationRequested();
            bool remove = false;
            try
            {
                // An active instance holds this file exclusively.
                await using var stream = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.None, 4096, true);
                if (stream.Length is <= 0 or > 4096 || File.GetLastWriteTimeUtc(name) < DateTime.UtcNow.AddHours(-2))
                    remove = true;
                else
                {
                    var encrypted = new byte[stream.Length];
                    await stream.ReadExactlyAsync(encrypted, cancellation);
                    string[] fields = Encoding.UTF8.GetString(
                        ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser)).Split('\n');
                    if (fields.Length != 2 || !SessionProtocol.IsHomePath(fields[1]))
                        remove = true;
                    else if (fields[0] == origin.AbsoluteUri)
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                        deadline.CancelAfter(TimeSpan.FromSeconds(3));
                        await delete("/" + fields[1], deadline.Token);
                        remove = true;
                    }
                }
            }
            catch (CryptographicException) { remove = true; }
            catch (Exception error) when (!cancellation.IsCancellationRequested &&
                error is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or OperationCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning("Xbox pending session could not be cleared.");
            }
            if (remove)
                DeleteFile(name);
        }
    }

    public void Complete()
    {
        Dispose();
        DeleteFile(filename);
    }

    public void Dispose() => handle.Dispose();

    private static void DeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Xbox cleanup record could not be removed.");
        }
    }
}
