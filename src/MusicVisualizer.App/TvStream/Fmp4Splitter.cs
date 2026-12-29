using System.IO;
using System.Text;

namespace MusicVisualizer.TvStream;

/// <summary>
/// Splits a fragmented MP4 stream (as FFmpeg writes it with empty_moov + fragments) into what browsers'
/// Media Source Extensions want: the init segment (ftyp + moov) once, then each fragment (moof + mdat) whole.
/// </summary>
internal static class Fmp4Splitter
{
    /// <summary>Largest box accepted; anything bigger means the stream isn't what we think it is.</summary>
    private const long MaxBox = 64 * 1024 * 1024;

    /// <summary>Reads boxes until the stream ends (or turns out not to be MP4).</summary>
    public static void Split(Stream input, Action<byte[]> onInit, Action<byte[]> onFragment)
    {
        var init = new MemoryStream();
        byte[]? moof = null;
        var header = new byte[16];
        while (ReadBox(input, header, out string type) is { } box)
        {
            switch (type)
            {
                case "ftyp":
                    init.Write(box);
                    break;
                case "moov":
                    init.Write(box);
                    onInit(init.ToArray());
                    break;
                case "moof":
                    moof = box;
                    break;
                case "mdat" when moof != null:
                    var fragment = new byte[moof.Length + box.Length];
                    moof.CopyTo(fragment, 0);
                    box.CopyTo(fragment, moof.Length);
                    moof = null;
                    onFragment(fragment);
                    break;
            }
        }
    }

    /// <summary>Reads the next box whole, header included; null when the stream ends or isn't MP4.</summary>
    /// <param name="header">Scratch space for the box header (16 bytes).</param>
    private static byte[]? ReadBox(Stream input, byte[] header, out string type)
    {
        type = "";
        if (!ReadExactly(input, header.AsSpan(0, 8))) return null;
        long size = (uint)(header[0] << 24 | header[1] << 16 | header[2] << 8 | header[3]);
        type = Encoding.ASCII.GetString(header, 4, 4);
        int headerLen = 8;
        if (size == 1)
        {
            // A 64-bit box size follows the type.
            if (!ReadExactly(input, header.AsSpan(8, 8))) return null;
            size = 0;
            for (int i = 8; i < 16; i++) size = size << 8 | header[i];
            headerLen = 16;
        }
        if (size < headerLen || size > MaxBox) return null; // not a sane box: stop rather than misread
        var box = new byte[size];
        Array.Copy(header, box, headerLen);
        return ReadExactly(input, box.AsSpan(headerLen)) ? box : null;
    }

    /// <summary>avc1.PPCCLL (profile, constraints, level) from the init segment's avcC box, for MediaSource.</summary>
    public static string? ReadCodec(byte[] init)
    {
        int i = init.AsSpan().IndexOf("avcC"u8);
        if (i < 0 || i + 8 > init.Length) return null;
        return $"avc1.{init[i + 5]:x2}{init[i + 6]:x2}{init[i + 7]:x2}";
    }

    private static bool ReadExactly(Stream s, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = s.Read(buffer[read..]);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }
}
