using System;
using System.Drawing;

namespace ArtemisOS.Frontend
{
    public sealed class FrontendLayout
    {
        public Rectangle Header, Video, Toolbar, Footer;

        public static Size WindowForVideo(Size video, int longEdge, double scale)
        {
            double factor = longEdge / (double)Math.Max(video.Width, video.Height);
            int pad = (int)Math.Round(14 * scale);
            int chromeWidth = (int)Math.Round(52 * scale) + pad * 3;
            int chromeHeight = (int)Math.Round(65 * scale) + (int)Math.Round(35 * scale) + pad * 2;
            return new Size((int)Math.Round(video.Width * factor) + chromeWidth,
                (int)Math.Round(video.Height * factor) + chromeHeight);
        }

        internal static double PreviewChromeScale(Size workArea, double dpiScale)
        {
            // Keep space for the video and twelve toolbar buttons on small high-DPI displays.
            return Math.Min(dpiScale, Math.Min(workArea.Width / 360.0, workArea.Height / 600.0));
        }

        internal static Size PreviewWindowForVideo(Size video, Size workArea, double scale, int longEdge)
        {
            int margin = Math.Max(2, (int)Math.Round(24 * scale));
            Size chrome = WindowForVideo(video, 0, scale);
            int availableWidth = Math.Max(1, workArea.Width - chrome.Width - margin);
            int availableHeight = Math.Max(1, workArea.Height - chrome.Height - margin);
            double fit = Math.Min(availableWidth / (double)video.Width, availableHeight / (double)video.Height);
            int fittedEdge = Math.Max(1, (int)Math.Floor(Math.Max(video.Width, video.Height) * fit));
            return WindowForVideo(video, Math.Min(longEdge, fittedEdge), scale);
        }

        internal static Rectangle[] PreviewToolBounds(Rectangle toolbar, double scale, int count)
        {
            int side = (int)Math.Round(5 * scale);
            int edge = Math.Min((int)Math.Round(6 * scale), Math.Max(0, (toolbar.Height - count) / 2));
            int gap = Math.Min((int)Math.Round(8 * scale), Math.Max(0, (toolbar.Height - 2 * edge - count) / 3));
            int item = Math.Max(1, Math.Min((int)Math.Round(42 * scale), (toolbar.Height - 2 * edge - 3 * gap) / count));
            var bounds = new Rectangle[count];
            int y = toolbar.Top + edge;
            for (int i = 0; i < count; i++) {
                if (i == 3 || i == 7) y += gap;
                if (i == count - 2) y = Math.Max(y + gap, toolbar.Bottom - edge - 2 * item);
                bounds[i] = new Rectangle(toolbar.Left + side, y, toolbar.Width - 2 * side, item);
                y += item;
            }
            return bounds;
        }

        public static FrontendLayout Calculate(Size client, double scale, Size video)
        {
            if (scale <= 0 || video.Width <= 0 || video.Height <= 0)
                throw new ArgumentOutOfRangeException("scale");
            int pad = (int)Math.Round(14 * scale);
            int head = (int)Math.Round(65 * scale);
            int foot = (int)Math.Round(35 * scale);
            int rail = (int)Math.Round(52 * scale);
            var result = new FrontendLayout();
            result.Header = new Rectangle(0, 0, client.Width, head);
            result.Footer = new Rectangle(0, Math.Max(head, client.Height - foot), client.Width, foot);
            result.Toolbar = new Rectangle(client.Width - pad - rail, head + pad, rail,
                Math.Max(1, client.Height - head - foot - pad * 2));
            int aw = Math.Max(1, result.Toolbar.Left - pad * 2);
            int ah = Math.Max(1, result.Footer.Top - head - pad * 2);
            double fit = Math.Min(aw / (double)video.Width, ah / (double)video.Height);
            int w = Math.Max(1, (int)Math.Round(video.Width * fit));
            int h = Math.Max(1, (int)Math.Round(video.Height * fit));
            result.Video = new Rectangle(pad + (aw - w) / 2, head + pad + (ah - h) / 2, w, h);
            return result;
        }
    }
}
