using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace PlainFrame.Services;

/// <summary>
/// Ultra-fast pure-C# container header duration parser (MP4/MOV/M4V/3GP, MKV/WebM, AVI).
/// Parses headers in &lt;1ms per file with zero extra processes so F4 populates large playlists instantaneously.
/// </summary>
public static class DurationProber
{
    private static readonly ConcurrentDictionary<string, double> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static void RememberKnownDuration(string filePath, double duration)
    {
        if (string.IsNullOrEmpty(filePath) || !double.IsFinite(duration) || duration <= 0) return;
        try
        {
            var fi = new FileInfo(filePath);
            if (!fi.Exists) return;
            Cache[CacheKey(filePath, fi)] = duration;
        }
        catch { }
    }

    public static double TryGetCached(string filePath, long fileSize, long lastWriteUtcTicks)
    {
        string key = $"{filePath}|{fileSize}|{lastWriteUtcTicks}";
        return Cache.TryGetValue(key, out double hit) ? hit : 0;
    }

    public static double Probe(string filePath)
    {
        try
        {
            var fi = new FileInfo(filePath);
            if (!fi.Exists || fi.Length < 64) return 0;

            string key = CacheKey(filePath, fi);
            if (Cache.TryGetValue(key, out double hit)) return hit;

            string ext = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
            double sec = 0;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (ext is "mp4" or "m4v" or "mov" or "3gp" or "m4a")
                    sec = ParseMp4(fs, fi.Length);
                else if (ext is "mkv" or "webm")
                    sec = ParseMkv(fs, fi.Length);
                else if (ext == "avi")
                    sec = ParseAvi(fs, fi.Length);
            }

            double clean = double.IsFinite(sec) && sec > 0 && sec < 86400 * 7 ? sec : 0;
            Cache[key] = clean;
            return clean;
        }
        catch
        {
            return 0;
        }
    }

    private static string CacheKey(string path, FileInfo fi) => $"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";

    private static int ReadAt(FileStream fs, long pos, byte[] buf, int count)
    {
        if (pos < 0 || pos >= fs.Length) return 0;
        fs.Seek(pos, SeekOrigin.Begin);
        int total = 0;
        while (total < count)
        {
            int n = fs.Read(buf, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static double ParseMp4(FileStream fs, long fileSize)
    {
        byte[] hdr = new byte[16];
        byte[] body = new byte[36];
        long offset = 0;
        int safety = 0;

        while (offset + 8 <= fileSize && safety++ < 128)
        {
            int n = ReadAt(fs, offset, hdr, 16);
            if (n < 8) break;
            long boxSize = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
            string type = Encoding.ASCII.GetString(hdr, 4, 4);
            long hdrLen = 8;
            if (boxSize == 1 && n >= 16)
            {
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8, 8));
                hdrLen = 16;
            }
            else if (boxSize == 0)
            {
                boxSize = fileSize - offset;
            }
            if (boxSize < hdrLen || offset + boxSize > fileSize + 8) break;

            if (type == "moov")
            {
                long moovEnd = Math.Min(fileSize, offset + boxSize);
                long pos = offset + hdrLen;
                int inner = 0;
                while (pos + 8 <= moovEnd && inner++ < 64)
                {
                    int inN = ReadAt(fs, pos, hdr, 16);
                    if (inN < 8) break;
                    long isize = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
                    string itype = Encoding.ASCII.GetString(hdr, 4, 4);
                    long ihLen = 8;
                    if (isize == 1 && inN >= 16)
                    {
                        isize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.AsSpan(8, 8));
                        ihLen = 16;
                    }
                    else if (isize == 0)
                    {
                        isize = moovEnd - pos;
                    }
                    if (isize < ihLen) break;

                    if (itype == "mvhd")
                    {
                        int bn = ReadAt(fs, pos + ihLen, body, 36);
                        if (bn < 20) return 0;
                        byte version = body[0];
                        if (version == 1 && bn >= 32)
                        {
                            uint ts = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(20, 4));
                            ulong dur = BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(24, 8));
                            return ts > 0 && dur > 0 ? (double)dur / ts : 0;
                        }
                        if (version == 0 && bn >= 20)
                        {
                            uint ts = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(12, 4));
                            uint dur = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4));
                            return ts > 0 && dur > 0 ? (double)dur / ts : 0;
                        }
                    }
                    pos += isize;
                }
                return 0;
            }
            offset += boxSize;
        }
        return 0;
    }

    private static (long val, int len)? ReadVint(byte[] buf, int offset, int length, bool keepMarker)
    {
        if (offset >= length) return null;
        byte first = buf[offset];
        if (first == 0) return null;
        int mask = 0x80;
        int len = 1;
        while ((first & mask) == 0 && len < 8)
        {
            mask >>= 1;
            len++;
        }
        if (offset + len > length) return null;
        long val = keepMarker ? first : first & ~mask;
        for (int i = 1; i < len; i++)
            val = (val << 8) | buf[offset + i];
        return (val, len);
    }

    private static double ParseMkv(FileStream fs, long fileSize)
    {
        int probeLen = (int)Math.Min(fileSize, 512 * 1024);
        byte[] buf = new byte[probeLen];
        int n = ReadAt(fs, 0, buf, probeLen);
        int idx = -1;
        for (int i = 0; i < n - 12; i++)
        {
            if (buf[i] == 0x15 && buf[i + 1] == 0x49 && buf[i + 2] == 0xA9 && buf[i + 3] == 0x66)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return 0;
        var infoSize = ReadVint(buf, idx + 4, n, false);
        if (infoSize is null) return 0;
        int pos = idx + 4 + infoSize.Value.len;
        int end = (int)Math.Min(n, pos + infoSize.Value.val);

        long timeScale = 1_000_000;
        double durationRaw = 0;
        int guard = 0;
        while (pos < end && guard++ < 128)
        {
            var id = ReadVint(buf, pos, n, true);
            if (id is null) break;
            pos += id.Value.len;
            var sz = ReadVint(buf, pos, n, false);
            if (sz is null) break;
            pos += sz.Value.len;
            int szInt = (int)sz.Value.val;
            if (szInt < 0 || pos + szInt > n) break;

            if (id.Value.val == 0x2AD7B1 && szInt is >= 1 and <= 8)
            {
                long ts = 0;
                for (int i = 0; i < szInt; i++) ts = (ts << 8) | buf[pos + i];
                if (ts > 0) timeScale = ts;
            }
            else if (id.Value.val == 0x4489)
            {
                if (szInt == 4) durationRaw = BinaryPrimitives.ReadSingleBigEndian(buf.AsSpan(pos, 4));
                else if (szInt == 8) durationRaw = BinaryPrimitives.ReadDoubleBigEndian(buf.AsSpan(pos, 8));
            }
            pos += szInt;
        }
        if (durationRaw > 0 && timeScale > 0)
        {
            double sec = durationRaw * timeScale / 1e9;
            return double.IsFinite(sec) && sec > 0 ? sec : 0;
        }
        return 0;
    }

    private static double ParseAvi(FileStream fs, long fileSize)
    {
        int len = (int)Math.Min(fileSize, 4096);
        byte[] buf = new byte[len];
        int n = ReadAt(fs, 0, buf, len);
        if (n < 64) return 0;
        if (Encoding.ASCII.GetString(buf, 0, 4) != "RIFF" || Encoding.ASCII.GetString(buf, 8, 4) != "AVI ")
            return 0;
        int idx = -1;
        for (int i = 12; i < n - 28; i++)
        {
            if (buf[i] == 'a' && buf[i + 1] == 'v' && buf[i + 2] == 'i' && buf[i + 3] == 'h')
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return 0;
        uint usPerFrame = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(idx + 8, 4));
        uint totalFrames = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(idx + 24, 4));
        return usPerFrame > 0 && totalFrames > 0 ? (double)usPerFrame * totalFrames / 1e6 : 0;
    }
}
