using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace MusicVisualizer.TvStream;

/// <summary>
/// FFmpeg, which encodes the TV stream: finding it, downloading it on first use, and picking the best H.264
/// encoder the PC has. The download is the official LGPL build from BtbN/FFmpeg-Builds ("shared", ~80 MB), checked
/// against the release's published SHA-256 before anything is unpacked, into the app's own folder.
/// </summary>
public static class Ffmpeg
{
    private const string Release = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/";
    private const string ZipName = "ffmpeg-master-latest-win64-lgpl-shared.zip";

    /// <summary>Approximate download size, for the "download FFmpeg?" question.</summary>
    public const int DownloadMegabytes = 80;

    /// <summary>Where the app keeps its own copy: %LocalAppData%\MusicVisualizer\ffmpeg (removed on uninstall).</summary>
    public static string OwnFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicVisualizer", "ffmpeg");

    /// <summary>The app's own copy, then one on PATH, then a winget install; null if there's none.</summary>
    public static string? Find()
    {
        var own = Path.Combine(OwnFolder, "ffmpeg.exe");
        if (File.Exists(own)) return own;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { /* a malformed PATH entry: skip it */ }
        }
        // winget puts a link here; an app started before the install doesn't have it on PATH yet.
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "ffmpeg.exe");
        return File.Exists(winget) ? winget : null;
    }

    /// <summary>An H.264 encoder, the FFmpeg arguments for it at a given bitrate, and the pixel format it takes.</summary>
    public sealed record Encoder(string Name, string Label, Func<int, string> Args, string PixelFormat = "nv12");

    /// <summary>Hardware encoders first (NVIDIA, Intel, AMD), then Windows' own, then the CPU (not in LGPL builds).</summary>
    private static readonly Encoder[] Encoders =
    [
        new("h264_nvenc", "NVIDIA", m => $"-c:v h264_nvenc -preset p4 -tune ll -rc cbr -b:v {m}M -maxrate {m}M -bufsize {m * 500}k -bf 0 -profile:v high"),
        new("h264_qsv", "Intel", m => $"-c:v h264_qsv -preset faster -b:v {m}M -maxrate {m}M -bufsize {m * 500}k -bf 0 -profile:v high"),
        new("h264_amf", "AMD", m => $"-c:v h264_amf -usage lowlatency -rc cbr -b:v {m}M -maxrate {m}M -bufsize {m * 500}k -bf 0 -profile:v high"),
        new("h264_mf", "Windows", m => $"-c:v h264_mf -rate_control cbr -b:v {m}M -bf 0"),
        new("libx264", "CPU", m => $"-c:v libx264 -preset veryfast -tune zerolatency -b:v {m}M -maxrate {m}M -bufsize {m * 500}k -profile:v high", "yuv420p"),
    ];

    private static readonly Dictionary<string, Encoder?> Chosen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The first encoder that actually works here, tried with the same options and size the stream uses (being
    /// listed isn't enough: it needs the right GPU and driver, and accepts only some options). Remembered per
    /// FFmpeg, so restarts are quick.
    /// </summary>
    public static Encoder? PickEncoder(string exe)
    {
        lock (Chosen)
            if (Chosen.TryGetValue(exe, out var known)) return known;
        var found = Encoders.FirstOrDefault(e => Works(exe, e));
        lock (Chosen) Chosen[exe] = found;
        return found;
    }

    private static bool Works(string exe, Encoder e)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe,
                $"-hide_banner -loglevel error -f lavfi -i color=black:s=1920x1080:r=30:d=0.2 -frames:v 3 " +
                $"{e.Args(4)} -pix_fmt {e.PixelFormat} -f null -")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
            _ = p.StandardError.ReadToEndAsync(); // drained so it can't block; not waited on
            if (!p.WaitForExit(15000))
            {
                try { p.Kill(); } catch { /* it exited just now */ }
                return false; // a hung driver counts as not working
            }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Downloads FFmpeg into <see cref="OwnFolder"/>, reporting progress 0..1. Verifies the archive against the
    /// release's checksums before unpacking only what streaming needs (ffmpeg.exe and its DLLs). Returns the path
    /// to ffmpeg.exe; throws on failure (no connection, checksum mismatch...).
    /// </summary>
    public static async Task<string> DownloadAsync(IProgress<double>? progress, CancellationToken token)
    {
        // The release is rebuilt daily: if it was replaced between reading the checksums and the download, the
        // hashes won't match; one retry picks up the new pair.
        try { return await DownloadOnceAsync(progress, token); }
        catch (ChecksumMismatchException) { return await DownloadOnceAsync(progress, token); }
    }

    private sealed class ChecksumMismatchException(string message) : IOException(message);

    private static async Task<string> DownloadOnceAsync(IProgress<double>? progress, CancellationToken token)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MusicVisualizer");

        string expected = ExpectedHash(await http.GetStringAsync(Release + "checksums.sha256", token), ZipName)
            ?? throw new InvalidDataException("The FFmpeg release has no checksum for " + ZipName + ".");

        string tmp = Path.Combine(Path.GetTempPath(), $"mv-ffmpeg-{Guid.NewGuid():N}.zip");
        try
        {
            using (var response = await http.GetAsync(Release + ZipName, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? DownloadMegabytes * 1024L * 1024;
                await using var src = await response.Content.ReadAsStreamAsync(token);
                await using var dst = File.Create(tmp);
                var buf = new byte[81920];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, token)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), token);
                    done += n;
                    progress?.Report(Math.Min(1, done / (double)total));
                }
            }

            string actual;
            await using (var f = File.OpenRead(tmp))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(f, token));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new ChecksumMismatchException("The FFmpeg download didn't match its published checksum, so it wasn't used.");

            // Unpack into a fresh folder, then swap it in.
            string staging = OwnFolder + ".new";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            using (var zip = ZipFile.OpenRead(tmp))
            {
                foreach (var entry in zip.Entries)
                {
                    // Only bin\ffmpeg.exe and bin\*.dll (not ffplay/ffprobe, docs or headers).
                    var parts = entry.FullName.Split('/');
                    if (parts.Length < 2 || parts[^2] != "bin") continue;
                    var name = parts[^1];
                    if (name != "ffmpeg.exe" && !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    entry.ExtractToFile(Path.Combine(staging, name), overwrite: true);
                }
            }
            if (!File.Exists(Path.Combine(staging, "ffmpeg.exe")))
                throw new InvalidDataException("The FFmpeg download didn't contain ffmpeg.exe.");
            if (Directory.Exists(OwnFolder)) Directory.Delete(OwnFolder, true);
            Directory.Move(staging, OwnFolder);
            return Path.Combine(OwnFolder, "ffmpeg.exe");
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* a leftover temp file is harmless */ }
        }
    }

    /// <summary>The hash for <paramref name="fileName"/> in a sha256sum-style list ("hash  name" per line).</summary>
    internal static string? ExpectedHash(string checksums, string fileName)
    {
        foreach (var line in checksums.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Trim().TrimStart('*') == fileName) return parts[0];
        }
        return null;
    }
}
