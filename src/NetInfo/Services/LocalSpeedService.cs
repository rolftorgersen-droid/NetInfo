using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NetInfo.Services;

/// <summary>Resultatet av ett hastighetstest i hemnätet.</summary>
public sealed record LocalSpeedResult(double DownMbps, double UpMbps, bool Uncached);

/// <summary>
/// Mäter hastigheten i det egna nätet mot en delad mapp, t.ex. på en Synology-NAS (\\nas\mapp).
/// Till skillnad från ett vanligt hastighetstest mäts bara vägen dator → Wi-Fi → router → NAS,
/// så bredbandet påverkar inte resultatet.
/// NetInfo skriver en tillfällig testfil (uppladdning), läser tillbaka den (nedladdning) och tar sedan bort den.
/// Filen öppnas utan Windows filcache, annars skulle läsningen komma från datorns minne i stället för nätet.
/// </summary>
public static class LocalSpeedService
{
    private const string TestFileName = "netinfo-hastighetstest.tmp";
    private const int Chunk = 4 * 1024 * 1024;           // 4 MB per skrivning/läsning
    private const long MaxBytes = 1024L * 1024 * 1024;    // högst 1 GB per riktning
    private const FileOptions NoBuffering = (FileOptions)0x20000000; // FILE_FLAG_NO_BUFFERING

    /// <summary>Kontrollerar att mappen finns och går att skriva i. Returnerar ett felmeddelande, eller null om allt är bra.</summary>
    public static string? Validate(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return L.T("Ange en mapp, t.ex. \\\\nas\\public.", "Enter a folder, for example \\\\nas\\public.");
        try
        {
            if (!Directory.Exists(folder)) return L.T("Mappen hittades inte. Kontrollera namnet och att NAS:en är igång.", "The folder was not found. Check the name and that the NAS is running.");
            var probe = Path.Combine(folder, $"netinfo-prov-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, [1]);
            File.Delete(probe);
            return null;
        }
        catch (UnauthorizedAccessException) { return L.T("NetInfo får inte skriva i mappen. Välj en mapp där ditt konto har skrivrätt.", "NetInfo is not allowed to write to the folder. Choose a folder where your account has write access."); }
        catch (Exception ex) { return L.T($"Mappen gick inte att använda: {ex.Message}", $"The folder could not be used: {ex.Message}"); }
    }

    /// <summary>Kör testet: först uppladdning, sedan nedladdning, högst <paramref name="seconds"/> sekunder per riktning.</summary>
    public static async Task<LocalSpeedResult> RunAsync(string folder, double seconds = 4, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var path = Path.Combine(folder, TestFileName);
        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    progress?.Report(L.T("Uppladdning till NAS…", "Uploading to the NAS…"));
                    var (up, written) = Write(path, seconds, NoBuffering | FileOptions.WriteThrough, ct);
                    progress?.Report(L.T("Nedladdning från NAS…", "Downloading from the NAS…"));
                    var down = Read(path, written, seconds, NoBuffering, ct);
                    return new LocalSpeedResult(down, up, true);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException && !ct.IsCancellationRequested)
                {
                    // Vissa enheter klarar inte okachad åtkomst. Mät ändå – men läsningen kan då delvis komma från cachen.
                    progress?.Report(L.T("Mäter med vanlig filåtkomst…", "Measuring with normal file access…"));
                    var (up, written) = Write(path, seconds, FileOptions.WriteThrough, ct);
                    var down = Read(path, written, seconds, FileOptions.None, ct);
                    return new LocalSpeedResult(down, up, false);
                }
            }, ct);
        }
        finally
        {
            try { File.Delete(path); } catch { /* tas bort nästa gång */ }
        }
    }

    private static unsafe (double Mbps, long Bytes) Write(string path, double seconds, FileOptions options, CancellationToken ct)
    {
        var mem = (byte*)NativeMemory.AlignedAlloc(Chunk, 4096); // okachad åtkomst kräver justerat minne
        try
        {
            var span = new Span<byte>(mem, Chunk);
            Random.Shared.NextBytes(span); // slumpdata – går inte att komprimera på vägen
            using var handle = File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.None, options);
            long offset = 0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds && offset < MaxBytes)
            {
                ct.ThrowIfCancellationRequested();
                RandomAccess.Write(handle, span, offset);
                offset += Chunk;
            }
            sw.Stop();
            return (Mbps(offset, sw.Elapsed), offset);
        }
        finally { NativeMemory.AlignedFree(mem); }
    }

    private static unsafe double Read(string path, long length, double seconds, FileOptions options, CancellationToken ct)
    {
        if (length <= 0) return 0;
        var mem = (byte*)NativeMemory.AlignedAlloc(Chunk, 4096);
        try
        {
            var span = new Span<byte>(mem, Chunk);
            using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, options);
            long total = 0, offset = 0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                ct.ThrowIfCancellationRequested();
                if (offset >= length) offset = 0; // läs filen igen om den tar slut
                int n = RandomAccess.Read(handle, span, offset);
                if (n <= 0) { if (offset == 0) break; offset = 0; continue; }
                offset += n;
                total += n;
            }
            sw.Stop();
            return Mbps(total, sw.Elapsed);
        }
        finally { NativeMemory.AlignedFree(mem); }
    }

    private static double Mbps(long bytes, TimeSpan time) =>
        time.TotalSeconds <= 0 ? 0 : bytes * 8 / time.TotalSeconds / 1_000_000;
}
