using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NowPlayingWidget
{
    static class Images
    {
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        static readonly Dictionary<string, Task<BitmapSource>> cache = new Dictionary<string, Task<BitmapSource>>();

        // Windows allows two downloads at a time from one place, which makes a page of covers trickle in.
        static Images() { System.Net.ServicePointManager.DefaultConnectionLimit = 12; }

        public static void Forget() { cache.Clear(); }

        // Returns null if the image cannot be loaded.
        public static Task<BitmapSource> Load(string url, int pixels = 120)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return Task.FromResult<BitmapSource>(null);
            // Google's image servers return whatever size the address asks for.
            url = Regex.Replace(url, @"=w\d+-h\d+", "=w" + pixels + "-h" + pixels);
            url = Regex.Replace(url, @"=s\d+", "=s" + pixels);
            Task<BitmapSource> task;
            if (cache.TryGetValue(url, out task) && !(task.IsCompleted && task.Result == null)) return task;
            if (cache.Count > 400) cache.Clear();
            return cache[url] = Fetch(url, pixels);
        }

        static async Task<BitmapSource> Fetch(string url, int pixels)
        {
            try
            {
                var bytes = await http.GetByteArrayAsync(url).ConfigureAwait(false);
                return Decode(bytes, pixels);
            }
            catch (Exception) { return null; }
        }

        // A soft, heavily blurred version of the cover, calmed down so text on top stays readable:
        // colours move towards grey, then towards white (light theme) or black (dark theme).
        // width and height only set the shape: the image is stretched over whatever it fills.
        public static BitmapSource Wash(BitmapSource image, bool light, int width = 96, int height = 40)
        {
            const int cells = 4;
            var small = new FormatConvertedBitmap(new TransformedBitmap(image, new ScaleTransform(32.0 / image.PixelWidth, 32.0 / image.PixelHeight)), PixelFormats.Bgr32, null, 0);
            int w = small.PixelWidth, h = small.PixelHeight;
            var source = new byte[w * h * 4];
            small.CopyPixels(source, w * 4, 0);

            // Average colour of each cell.
            var cell = new double[cells, cells, 3];
            var count = new int[cells, cells];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int cx = x * cells / w, cy = y * cells / h;
                    count[cx, cy]++;
                    for (int c = 0; c < 3; c++) cell[cx, cy, c] += source[(y * w + x) * 4 + c];
                }

            // Blend smoothly between the cells.
            var result = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    double fx = x * (cells - 1.0) / (width - 1), fy = y * (cells - 1.0) / (height - 1);
                    int x0 = Math.Min((int)fx, cells - 2), y0 = Math.Min((int)fy, cells - 2);
                    double tx = Ease(fx - x0), ty = Ease(fy - y0);
                    double omtX = 1 - tx, omtY = 1 - ty;
                    double m0 = (Cell(cell, count, x0, y0, 0) * omtX + Cell(cell, count, x0 + 1, y0, 0) * tx) * omtY
                              + (Cell(cell, count, x0, y0 + 1, 0) * omtX + Cell(cell, count, x0 + 1, y0 + 1, 0) * tx) * ty;
                    double m1 = (Cell(cell, count, x0, y0, 1) * omtX + Cell(cell, count, x0 + 1, y0, 1) * tx) * omtY
                              + (Cell(cell, count, x0, y0 + 1, 1) * omtX + Cell(cell, count, x0 + 1, y0 + 1, 1) * tx) * ty;
                    double m2 = (Cell(cell, count, x0, y0, 2) * omtX + Cell(cell, count, x0 + 1, y0, 2) * tx) * omtY
                              + (Cell(cell, count, x0, y0 + 1, 2) * omtX + Cell(cell, count, x0 + 1, y0 + 1, 2) * tx) * ty;
                    double grey = m0 * 0.07 + m1 * 0.72 + m2 * 0.21;
                    // Dark covers would turn grey when mixed with white, so brighten them first.
                    double lift = Math.Pow(235 / Math.Max(40, Math.Max(m0, Math.Max(m1, m2))), 0.7);
                    int idx = (y * width + x) * 4;
                    double c0 = m0 * 0.50 + grey * 0.50;
                    double c1 = m1 * 0.50 + grey * 0.50;
                    double c2 = m2 * 0.50 + grey * 0.50;
                    result[idx] = (byte)(light ? Math.Min(255, c0 * lift) * 0.26 + 255 * 0.74 : c0 * 0.28);
                    result[idx + 1] = (byte)(light ? Math.Min(255, c1 * lift) * 0.26 + 255 * 0.74 : c1 * 0.28);
                    result[idx + 2] = (byte)(light ? Math.Min(255, c2 * lift) * 0.26 + 255 * 0.74 : c2 * 0.28);
                }
            var wash = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, result, width * 4);
            wash.Freeze();
            return wash;
        }

        static double Ease(double t) { return t * t * (3 - 2 * t); }
        static double Cell(double[,,] sum, int[,] count, int x, int y, int c) { return sum[x, y, c] / Math.Max(1, count[x, y]); }

        // Spotify's app hands Windows a 300x300 picture with the cover inset above a Spotify logo, on a
        // see-through background. Cut out just the cover; any other picture is left alone.
        public static BitmapSource WithoutSpotifyFrame(byte[] bytes, int height)
        {
            var whole = Decode(bytes, 0);
            if (whole.PixelWidth != 300 || whole.PixelHeight != 300) return Decode(bytes, height);
            var pixels = new FormatConvertedBitmap(whole, PixelFormats.Bgra32, null, 0);
            var side = new byte[4];
            foreach (int x in new[] { 10, 290 })
            {
                pixels.CopyPixels(new System.Windows.Int32Rect(x, 150, 1, 1), side, 4, 0);
                if (side[3] != 0) return Decode(bytes, height);
            }
            var cover = new CroppedBitmap(whole, new System.Windows.Int32Rect(33, 0, 234, 234));
            cover.Freeze();
            return cover;
        }

        public static BitmapSource Decode(byte[] bytes, int height)
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelHeight = height;
            b.StreamSource = new MemoryStream(bytes);
            b.EndInit();
            b.Freeze();
            return b;
        }
    }
}
