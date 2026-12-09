using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace WildFireCheck
{
    /// <summary>
    /// Animated GIFs and short videos in community chat (photos stay in CommunityImages.cs).
    ///
    ///   • Kind is decided from the file's first bytes, never from its name or the browser's word:
    ///       GIF with more than one frame → "gif", MP4 / MOV (iPhone, Android) → "mp4", WebM (browser recordings) → "webm".
    ///       A one-frame GIF is just a picture and goes through the normal photo path.
    ///   • Videos keep their original picture and sound (the server can't re-encode video), but every metadata box
    ///     is wiped (renamed to "free" and filled with zeros): iPhones and many Android phones store the GPS location where the video was taken in
    ///     moov/udta (©xyz) or moov/meta (com.apple.quicktime.location.ISO6709). Those boxes are renamed to "free",
    ///     which players skip, so the file still plays exactly the same.
    ///   • Limits: video up to 50 MB and 3 minutes, GIF up to 10 MB.
    ///   • A preview picture (first frame) is stored as the "_t.jpg" thumbnail: for GIFs the server makes it, for videos
    ///     the website / app sends one (a re-encoded JPEG, so it has no metadata either). Without one, a play button is shown.
    ///   • Files live next to the photos in App_Data/community-images and are served by CommunityImage.ashx
    ///     (with byte-range support, which iPhones need to play video).
    /// </summary>
    public static class CommunityMedia
    {
        public const int MaxVideoBytes = 50 * 1024 * 1024;
        public const int MaxGifBytes = 10 * 1024 * 1024;
        public const int MaxVideoSeconds = 180;
        private const long MaxGifPixelFrames = 400000000; // width × height × frames: rejects GIF "bombs"

        public static readonly string[] Extensions = { ".gif", ".mp4", ".webm", ".m4a", ".wav" };
        public const int MaxVoiceBytes = 10 * 1024 * 1024;
        public const int MaxVoiceSeconds = 300;

        /// <summary>"gif", "mp4", "webm" or null (= treat as a photo).</summary>
        public static string Sniff(Stream s)
        {
            var b = new byte[12];
            long pos = s.Position;
            int n = s.Read(b, 0, 12);
            s.Position = pos;
            if (n < 12) return null;
            if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return "gif";
            if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p') return "mp4";
            if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return "webm";
            if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'A' && b[10] == 'V' && b[11] == 'E') return "wav";
            return null;
        }

        public static string ContentType(string ext)
        {
            switch (ext)
            {
                case ".gif": return "image/gif";
                case ".mp4": return "video/mp4";
                case ".webm": return "video/webm";
                case ".m4a": return "audio/mp4";
                case ".wav": return "audio/wav";
                default: return "image/jpeg";
            }
        }

        // ------------------------------------------------------------------ GIF
        /// <summary>True when this GIF is animated (more than one frame). Returns false for a still GIF or an unreadable one.</summary>
        public static bool IsAnimatedGif(Stream s)
        {
            long pos = s.Position;
            try
            {
                using (var img = Image.FromStream(s, false, false))
                    return img.FrameDimensionsList.Length > 0 && img.GetFrameCount(new FrameDimension(img.FrameDimensionsList[0])) > 1;
            }
            catch { return false; }
            finally { s.Position = pos; }
        }

        public static CommunityImages.Saved SaveGif(Stream upload, int length, out string error)
        {
            error = null;
            if (length > MaxGifBytes) { error = "That GIF is too large. Please choose one under 10 MB."; return null; }
            var ms = new MemoryStream();
            upload.CopyTo(ms);
            ms.Position = 0;

            Image img;
            try { img = Image.FromStream(ms, false, false); }
            catch { error = "That GIF couldn't be read."; return null; }
            using (img)
            {
                int frames = 1;
                try { frames = img.GetFrameCount(new FrameDimension(img.FrameDimensionsList[0])); } catch { }
                if (img.Width < 16 || img.Height < 16) { error = "That GIF is too small."; return null; }
                if ((long)img.Width * img.Height > CommunityImages.MaxPixels || (long)img.Width * img.Height * frames > MaxGifPixelFrames)
                { error = "That GIF is too large. Please choose a smaller one."; return null; }

                string month, token, dir = NewSlot(out month, out token);
                string full = Path.Combine(dir, token + ".gif"), thumb = Path.Combine(dir, token + "_t.jpg");
                try
                {
                    File.WriteAllBytes(full, ms.ToArray()); // the original animation (GIFs carry no GPS location)
                    img.SelectActiveFrame(new FrameDimension(img.FrameDimensionsList[0]), 0);
                    CommunityImages.WriteThumb(img, thumb);
                    return new CommunityImages.Saved { Id = month + "/" + token, Width = img.Width, Height = img.Height, Kind = "gif" };
                }
                catch (Exception ex)
                {
                    TryDelete(full); TryDelete(thumb);
                    AdminAuth.Log("Community GIF save failed: " + ex.Message);
                    error = "That GIF couldn't be saved. Try a different one.";
                    return null;
                }
            }
        }

        // ------------------------------------------------------------------ video
        public static CommunityImages.Saved SaveVideo(Stream upload, int length, string kind, Stream poster, out string error)
        {
            error = null;
            if (length > MaxVideoBytes) { error = "That video is too large. Please choose one under 50 MB (about 1 minute of phone video)."; return null; }

            string month, token, dir = NewSlot(out month, out token);
            string ext = kind == "webm" ? ".webm" : ".mp4";
            string tmp = Path.Combine(dir, token + ".upload"), full = Path.Combine(dir, token + ext), thumb = Path.Combine(dir, token + "_t.jpg");
            try
            {
                using (var f = File.Create(tmp)) upload.CopyTo(f);

                int secs = 0;
                if (kind == "mp4")
                {
                    double seconds; bool hasVideo;
                    string why = SanitizeMp4(tmp, out seconds, out hasVideo);
                    if (why != null) { TryDelete(tmp); error = why; return null; }
                    if (!hasVideo)
                    {
                        // Sound only (MP4 / M4A): a voice message from the phone app
                        if (length > MaxVoiceBytes) { TryDelete(tmp); error = "That voice message is too large."; return null; }
                        if (seconds > MaxVoiceSeconds + 0.5) { TryDelete(tmp); error = "Voice messages can be up to 5 minutes long."; return null; }
                        if (seconds > 0 && seconds < 0.5) { TryDelete(tmp); error = "That voice message is too short."; return null; }
                        string voice = Path.Combine(dir, token + ".m4a");
                        File.Move(tmp, voice);
                        return new CommunityImages.Saved { Id = month + "/" + token, Width = 0, Height = 0, Kind = "voice", Seconds = (int)Math.Round(seconds) };
                    }
                    if (seconds > MaxVideoSeconds + 0.5) { TryDelete(tmp); error = "Videos can be up to 3 minutes long."; return null; }
                    secs = (int)Math.Round(seconds);
                }
                File.Move(tmp, full);

                int w = 0, h = 0;
                if (poster != null)
                {
                    try
                    {
                        using (var pm = new MemoryStream())
                        {
                            poster.CopyTo(pm);
                            pm.Position = 0;
                            if (pm.Length > 0 && pm.Length < 3 * 1024 * 1024)
                                using (var p = Image.FromStream(pm, false, false))
                                    if ((long)p.Width * p.Height <= CommunityImages.MaxPixels && p.Width >= 16 && p.Height >= 16)
                                    {
                                        CommunityImages.WriteThumb(p, thumb);
                                        w = p.Width; h = p.Height;
                                    }
                        }
                    }
                    catch { TryDelete(thumb); w = h = 0; } // no preview: a play button is shown instead
                }
                if (w == 0) { w = 640; h = 360; } // no preview: the 16:9 play-button picture is shown
                return new CommunityImages.Saved { Id = month + "/" + token, Width = w, Height = h, Kind = "video", Seconds = secs };
            }
            catch (Exception ex)
            {
                TryDelete(tmp); TryDelete(full); TryDelete(thumb);
                AdminAuth.Log("Community video save failed: " + ex.Message);
                error = "That video couldn't be saved. Try a different one.";
                return null;
            }
        }

        // ------------------------------------------------------------------ voice from the website (WAV)
        /// <summary>
        /// Voice message recorded on the website: plain WAV (16-bit PCM), which plays on iPhone, Android and every browser.
        /// The file is rebuilt with only its "fmt " and "data" parts, so any extra (metadata) chunks are dropped.
        /// </summary>
        public static CommunityImages.Saved SaveWav(Stream upload, int length, out string error)
        {
            error = null;
            if (length > MaxVoiceBytes) { error = "That voice message is too large."; return null; }
            byte[] all;
            using (var ms = new MemoryStream()) { upload.CopyTo(ms); all = ms.ToArray(); }

            int pos = 12, fmtAt = -1, fmtLen = 0, dataAt = -1, dataLen = 0;
            while (pos + 8 <= all.Length)
            {
                string id = Encoding.ASCII.GetString(all, pos, 4);
                long len = BitConverter.ToUInt32(all, pos + 4);
                if (pos + 8 + len > all.Length) len = all.Length - pos - 8; // recorder stopped mid-write: keep what's there
                if (id == "fmt " && fmtAt < 0) { fmtAt = pos + 8; fmtLen = (int)len; }
                else if (id == "data" && dataAt < 0) { dataAt = pos + 8; dataLen = (int)len; }
                pos += 8 + (int)len + (int)(len & 1); // chunks are padded to an even size
            }
            if (fmtAt < 0 || fmtLen < 16 || dataAt < 0) { error = "That voice message couldn't be read."; return null; }
            int format = BitConverter.ToUInt16(all, fmtAt), channels = BitConverter.ToUInt16(all, fmtAt + 2), bits = BitConverter.ToUInt16(all, fmtAt + 14);
            int rate = BitConverter.ToInt32(all, fmtAt + 4);
            if (format != 1 || channels < 1 || channels > 2 || bits != 16 || rate < 8000 || rate > 48000)
            { error = "That voice message couldn't be read."; return null; }
            double seconds = (double)dataLen / (rate * channels * 2);
            if (seconds < 0.5) { error = "That voice message is too short."; return null; }
            if (seconds > MaxVoiceSeconds + 0.5) { error = "Voice messages can be up to 5 minutes long."; return null; }

            string month, token, dir = NewSlot(out month, out token);
            string full = Path.Combine(dir, token + ".wav");
            try
            {
                using (var f = File.Create(full))
                using (var w = new BinaryWriter(f))
                {
                    w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(4 + 8 + 16 + 8 + dataLen); w.Write(Encoding.ASCII.GetBytes("WAVE"));
                    w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write(all, fmtAt, 16);
                    w.Write(Encoding.ASCII.GetBytes("data")); w.Write(dataLen); w.Write(all, dataAt, dataLen);
                }
                return new CommunityImages.Saved { Id = month + "/" + token, Width = 0, Height = 0, Kind = "voice", Seconds = (int)Math.Round(seconds) };
            }
            catch (Exception ex)
            {
                TryDelete(full);
                AdminAuth.Log("Community voice save failed: " + ex.Message);
                error = "That voice message couldn't be saved. Please try again.";
                return null;
            }
        }

        /// <summary>
        /// Walks the MP4 / MOV boxes and renames every metadata box ("udta", "meta", "uuid", XMP) to "free" in place.
        /// Also reads the length from "mvhd". Returns null when the file is fine, or the message to show.
        /// </summary>
        public static string SanitizeMp4(string path, out double seconds)
        {
            bool hasVideo;
            return SanitizeMp4(path, out seconds, out hasVideo);
        }

        /// <param name="hasVideo">False for sound-only files (voice messages): no track with a "vide" handler.</param>
        public static string SanitizeMp4(string path, out double seconds, out bool hasVideo)
        {
            seconds = 0;
            hasVideo = false;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool sawFtyp = false, sawMoov = false;
                long pos = 0, end = f.Length;
                int guard = 0;
                while (pos + 8 <= end && guard++ < 10000)
                {
                    long size; string type; int header;
                    if (!ReadBox(f, pos, end, out size, out type, out header)) return "That video file looks damaged.";
                    if (guard == 1 && type != "ftyp") return "Please choose an MP4 or MOV video.";
                    if (type == "ftyp") sawFtyp = true;
                    if (type == "moov") { sawMoov = true; WalkMoov(f, pos + header, pos + size, ref seconds, ref hasVideo, 0); }
                    else if (type == "meta" || type == "udta" || type == "uuid" || type == "XMP_") Wipe(f, pos, size, header);
                    pos += size;
                }
                if (!sawFtyp || !sawMoov) return "That video file looks incomplete. Please try another one.";
            }
            return null;
        }

        // Inside moov: wipe metadata at every level (moov, trak, mdia …) and read the duration from mvhd
        private static void WalkMoov(FileStream f, long start, long end, ref double seconds, ref bool hasVideo, int depth)
        {
            long pos = start;
            int guard = 0;
            while (pos + 8 <= end && guard++ < 10000)
            {
                long size; string type; int header;
                if (!ReadBox(f, pos, end, out size, out type, out header)) return;
                switch (type)
                {
                    case "udta": case "meta": case "uuid": case "XMP_":
                        Wipe(f, pos, size, header);
                        break;
                    case "mvhd":
                        seconds = ReadDuration(f, pos + header);
                        break;
                    case "hdlr":
                        // version/flags (4) + pre_defined (4) + handler type: "vide" = picture, "soun" = sound
                        var hb = new byte[4];
                        f.Position = pos + header + 8;
                        if (f.Read(hb, 0, 4) == 4 && Encoding.ASCII.GetString(hb) == "vide") hasVideo = true;
                        break;
                    case "trak": case "mdia": case "minf": case "edts":
                        if (depth < 6) WalkMoov(f, pos + header, pos + size, ref seconds, ref hasVideo, depth + 1);
                        break;
                }
                pos += size;
            }
        }

        private static bool ReadBox(FileStream f, long pos, long end, out long size, out string type, out int header)
        {
            size = 0; type = null; header = 8;
            var b = new byte[16];
            f.Position = pos;
            if (f.Read(b, 0, 8) < 8) return false;
            size = ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
            type = Encoding.ASCII.GetString(b, 4, 4);
            if (size == 1)
            {
                if (f.Read(b, 8, 8) < 8) return false;
                size = 0;
                for (int i = 8; i < 16; i++) size = (size << 8) | b[i];
                header = 16;
            }
            else if (size == 0) size = end - pos; // box runs to the end of the file
            return size >= header && pos + size <= end;
        }

        /// <summary>Turns the box into "free" and overwrites everything inside it with zeros (so the location can't be read from the file either).</summary>
        private static void Wipe(FileStream f, long boxPos, long size, int header)
        {
            f.Position = boxPos + 4;
            f.Write(Encoding.ASCII.GetBytes("free"), 0, 4);
            long left = size - header;
            if (left <= 0) return;
            var zeros = new byte[(int)Math.Min(left, 65536)];
            f.Position = boxPos + header;
            while (left > 0)
            {
                int n = (int)Math.Min(left, zeros.Length);
                f.Write(zeros, 0, n);
                left -= n;
            }
        }

        private static double ReadDuration(FileStream f, long body)
        {
            try
            {
                var b = new byte[32];
                f.Position = body;
                if (f.Read(b, 0, 32) < 20) return 0;
                long timescale, duration;
                if (b[0] == 1)
                {
                    timescale = Be(b, 20, 4);
                    duration = Be(b, 24, 8);
                }
                else
                {
                    timescale = Be(b, 12, 4);
                    duration = Be(b, 16, 4);
                }
                return timescale > 0 ? (double)duration / timescale : 0;
            }
            catch { return 0; }
        }

        private static long Be(byte[] b, int at, int len)
        {
            long v = 0;
            for (int i = 0; i < len; i++) v = (v << 8) | b[at + i];
            return v;
        }

        // ------------------------------------------------------------------ preview for a video without one
        private static byte[] _placeholder, _voicePlaceholder;

        /// <summary>For older app versions that show every chat attachment as a picture: an orange "voice message" card.</summary>
        public static byte[] VoicePlaceholderJpeg()
        {
            if (_voicePlaceholder != null) return _voicePlaceholder;
            using (var bmp = new Bitmap(640, 200))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(Color.FromArgb(253, 240, 234));
                    using (var ember = new SolidBrush(Color.FromArgb(238, 90, 43)))
                    {
                        g.FillEllipse(ember, 40, 60, 80, 80);
                        // sound bars
                        int[] bars = { 30, 60, 90, 50, 110, 70, 40, 95, 60, 30, 75, 45, 100, 55, 35, 80, 50, 25 };
                        for (int i = 0; i < bars.Length; i++) g.FillRectangle(ember, 150 + i * 24, 100 - bars[i] / 2, 12, bars[i]);
                    }
                    using (var white = new SolidBrush(Color.White))
                        g.FillPolygon(white, new[] { new Point(69, 80), new Point(69, 120), new Point(102, 100) });
                }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Jpeg);
                    _voicePlaceholder = ms.ToArray();
                }
            }
            return _voicePlaceholder;
        }

        /// <summary>A dark 16:9 JPEG with a play button (made once, kept in memory).</summary>
        public static byte[] PlaceholderJpeg()
        {
            if (_placeholder != null) return _placeholder;
            using (var bmp = new Bitmap(640, 360))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(Color.FromArgb(28, 31, 35));
                    using (var circle = new SolidBrush(Color.FromArgb(238, 90, 43)))
                        g.FillEllipse(circle, 280, 140, 80, 80);
                    using (var white = new SolidBrush(Color.White))
                        g.FillPolygon(white, new[] { new Point(309, 160), new Point(309, 200), new Point(342, 180) });
                }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Jpeg);
                    _placeholder = ms.ToArray();
                }
            }
            return _placeholder;
        }

        // ------------------------------------------------------------------ helpers
        private static string NewSlot(out string month, out string token)
        {
            month = DateTime.UtcNow.ToString("yyyyMM");
            token = Community.RandomToken(18);
            string dir = Path.Combine(CommunityImages.Root, month);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDelete(string path)
        {
            try { if (path != null && File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
