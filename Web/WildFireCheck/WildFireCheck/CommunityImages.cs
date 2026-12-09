using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Hosting;

namespace WildFireCheck
{
    /// <summary>
    /// Community chat photos.
    ///  • Every upload is decoded and RE-ENCODED as a fresh JPEG on the server: this strips all metadata
    ///    (GPS location, camera info) and neutralises files that only pretend to be images.
    ///  • Two sizes are stored: full (max 1600 px) and thumbnail (max 480 px).
    ///  • Files live in App_Data/community-images (never served directly by IIS); CommunityImage.ashx serves them
    ///    only while the message is visible, so deleting/hiding a message also hides its photo.
    /// </summary>
    public static class CommunityImages
    {
        public const int MaxUploadBytes = 3800 * 1024;   // just under the 4 MB request limit in Web.config
        public const long MaxPixels = 40000000;          // 40 MP: rejects "decompression bombs"
        private const int FullSize = 1600, ThumbSize = 480;
        private static readonly Regex IdRx = new Regex(@"^\d{6}/[A-Za-z0-9_-]{20,40}$", RegexOptions.Compiled);

        /// <summary>Kind: "photo", "gif" or "video" (see CommunityMedia.cs for GIFs and videos).</summary>
        public class Saved { public string Id; public int Width; public int Height; public string Kind = "photo"; public int Seconds; }

        public static string Root => HostingEnvironment.MapPath("~/App_Data/community-images");

        public static bool ValidId(string id) => !string.IsNullOrEmpty(id) && IdRx.IsMatch(id);

        /// <summary>Path for an image id ("yyyyMM/token") and size ("t" thumbnail or "f" full). Null if the id is invalid.</summary>
        public static string PathFor(string id, string size)
        {
            if (!ValidId(id)) return null;
            var parts = id.Split('/');
            return Path.Combine(Root, parts[0], parts[1] + (size == "t" ? "_t" : "") + ".jpg");
        }

        /// <summary>The full-size file of any kind (photo .jpg, animated .gif, video .mp4 / .webm), or null if none exists.</summary>
        public static string FullFile(string id, out string ext)
        {
            ext = null;
            if (!ValidId(id)) return null;
            var parts = id.Split('/');
            foreach (var e in new[] { ".jpg" }.Concat(CommunityMedia.Extensions))
            {
                string p = Path.Combine(Root, parts[0], parts[1] + e);
                if (File.Exists(p)) { ext = e; return p; }
            }
            return null;
        }

        /// <summary>The small preview JPEG (480 px). Also used for GIF first frames and video posters.</summary>
        public static void WriteThumb(Image src, string path) => WriteJpeg(src, ThumbSize, path, 78L);

        public static Saved Save(Stream upload, out string error)
        {
            error = null;
            // Copy into memory (GDI+ needs the stream open for the image's lifetime; size already capped)
            var ms = new MemoryStream();
            upload.CopyTo(ms);
            ms.Position = 0;

            if (!LooksLikeImage(ms)) { error = "Please choose a JPG, PNG, GIF or WebP photo."; return null; }

            Image src;
            try { src = Image.FromStream(ms, false, false); } // header only; pixels decoded when drawn
            catch { error = "That file couldn't be read as a photo. Try a JPG or PNG."; return null; }

            using (src)
            {
                if (src.Width < 16 || src.Height < 16) { error = "That image is too small."; return null; }
                if ((long)src.Width * src.Height > MaxPixels) { error = "That image is too large. Please use a smaller photo."; return null; }

                ApplyExifOrientation(src);

                string month = DateTime.UtcNow.ToString("yyyyMM");
                string token = Community.RandomToken(18);
                string dir = Path.Combine(Root, month);
                Directory.CreateDirectory(dir);
                string full = Path.Combine(dir, token + ".jpg"), thumb = Path.Combine(dir, token + "_t.jpg");
                try
                {
                    var size = WriteJpeg(src, FullSize, full, 82L);
                    WriteJpeg(src, ThumbSize, thumb, 78L);
                    return new Saved { Id = month + "/" + token, Width = size.Width, Height = size.Height };
                }
                catch (Exception ex)
                {
                    TryDelete(full); TryDelete(thumb);
                    AdminAuth.Log("Community image save failed: " + ex.Message);
                    error = "That photo couldn't be processed. Try a different one.";
                    return null;
                }
            }
        }

        public static void Delete(string id)
        {
            if (!ValidId(id)) return;
            TryDelete(PathFor(id, "f"));
            TryDelete(PathFor(id, "t"));
            var parts = id.Split('/');
            foreach (var e in CommunityMedia.Extensions) TryDelete(Path.Combine(Root, parts[0], parts[1] + e));
        }

        // ------------------------------------------------------------------ helpers
        private static Size WriteJpeg(Image src, int max, string path, long quality)
        {
            double scale = Math.Min(1.0, (double)max / Math.Max(src.Width, src.Height));
            int w = Math.Max(1, (int)Math.Round(src.Width * scale)), h = Math.Max(1, (int)Math.Round(src.Height * scale));
            using (var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White); // transparent PNGs get a white background
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (var attrs = new ImageAttributes())
                    {
                        attrs.SetWrapMode(WrapMode.TileFlipXY); // no dark edge artifacts
                        g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
                    }
                }
                var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                using (var ep = new EncoderParameters(1))
                {
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                    bmp.Save(path, codec, ep); // new bitmap → no EXIF/GPS carried over
                }
            }
            return new Size(w, h);
        }

        private static void ApplyExifOrientation(Image img)
        {
            const int OrientationId = 0x0112;
            if (!img.PropertyIdList.Contains(OrientationId)) return;
            int o = img.GetPropertyItem(OrientationId).Value[0];
            RotateFlipType t;
            switch (o)
            {
                case 2: t = RotateFlipType.RotateNoneFlipX; break;
                case 3: t = RotateFlipType.Rotate180FlipNone; break;
                case 4: t = RotateFlipType.Rotate180FlipX; break;
                case 5: t = RotateFlipType.Rotate90FlipX; break;
                case 6: t = RotateFlipType.Rotate90FlipNone; break;
                case 7: t = RotateFlipType.Rotate270FlipX; break;
                case 8: t = RotateFlipType.Rotate270FlipNone; break;
                default: return;
            }
            img.RotateFlip(t);
        }

        // Magic-byte check: JPEG, PNG, GIF, WebP (RIFF....WEBP), BMP
        private static bool LooksLikeImage(Stream s)
        {
            var b = new byte[12];
            int n = s.Read(b, 0, 12);
            s.Position = 0;
            if (n < 4) return false;
            if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return true;
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true;
            if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return true;
            if (n >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return true;
            if (b[0] == 0x42 && b[1] == 0x4D) return true;
            return false;
        }

        private static void TryDelete(string path)
        {
            try { if (path != null && File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
