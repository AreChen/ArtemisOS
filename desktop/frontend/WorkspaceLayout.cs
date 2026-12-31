using System;
using System.Collections.Generic;
using System.Drawing;

namespace ArtemisOS.Frontend
{
    internal struct WorkspaceSlot
    {
        internal Rectangle Card, Video;
        internal int Header, Footer;
        internal Rectangle Tools;
    }

    internal static class WorkspaceLayout
    {
        // Move the navigation keys to a side rail so that portrait focus gains height
        // even on a wide display where all four previews already fit in one row.
        internal static WorkspaceSlot Focus(Rectangle space,Size video,double scale)
        {
            int rail=(int)Math.Round(44*scale),gap=(int)Math.Round(10*scale);
            int height=space.Height-4,tools=(int)Math.Round(224*scale);
            int width=video.Height>0 ? (int)Math.Round(height*video.Width/(double)video.Height) : 0;
            int total=width+4+rail+gap;
            if (width<1 || total>space.Width || tools>height)
                return Fit(space,new[]{video},scale)[0];
            return new WorkspaceSlot {
                Card=new Rectangle(space.X+(space.Width-total)/2,space.Y,total,space.Height),
                Video=new Rectangle(2,2,width,height),
                Tools=new Rectangle(total-rail,(space.Height-tools)/2,rail,tools)
            };
        }

        // Score the actual visible image (including the cost of per-device controls).
        // This keeps 4 portrait phones side by side on a laptop but wraps on a narrow screen.
        internal static WorkspaceSlot[] Fit(Rectangle space, IList<Size> videos, double scale)
        {
            int count = videos.Count;
            var result = new WorkspaceSlot[count];
            if (count == 0 || space.Width < 1 || space.Height < 1) return result;
            double best = -1;
            int gutter = Math.Max(4, (int)Math.Round(12 * scale));
            var aspects = new double[count];
            for (int i=0;i<count;i++) aspects[i] = videos[i].Width>0 && videos[i].Height>0 ?
                videos[i].Width/(double)videos[i].Height : .45;
            for (int cols = 1; cols <= count; cols++) {
                int rows = (count + cols - 1) / cols;
                int w = (space.Width - gutter * (cols - 1)) / cols;
                int h = (space.Height - gutter * (rows - 1)) / rows;
                if (w < 24 || h < 40) continue;
                int top = Math.Min(h / 4, (int)Math.Round(38 * scale));
                int bottom = h < 160 * scale || w < 97 * scale ? 0 : (int)Math.Round(38 * scale);
                int inner = Math.Max(1, h - top - bottom - 4);
                double sum = 0, smallest = Double.MaxValue;
                var slots = new WorkspaceSlot[count];
                for (int r = 0; r < rows; r++) {
                    int start = r * cols, end = Math.Min(start + cols, count), width = 0;
                    // A horizontal device needs more width to remain readable beside upright phones.
                    // Distribute spare space by the square root of the ratio to balance visible areas.
                    double weight = 0;
                    int available = space.Width - (end-start-1)*gutter;
                    int min = Math.Min(w,Math.Max(24,(int)(94*scale)));
                    for (int j=start;j<end;j++) weight+=Math.Sqrt(aspects[j]);
                    for (int i = start; i < end; i++) {
                        double aspect=aspects[i];
                        int limit=min+(int)((available-min*(end-start))*Math.Sqrt(aspect)/weight);
                        int vw = Math.Max(1, Math.Min(limit - 4, (int)(inner * aspect)));
                        int vh = Math.Max(1, Math.Min(inner, (int)Math.Round(vw / aspect)));
                        int cw = Math.Min(limit, Math.Max((int)(158 * scale), vw + 4));
                        int ch = vh + top + bottom + 4;
                        int y = space.Top + r * (h + gutter) + (h - ch) / 2;
                        slots[i] = new WorkspaceSlot {
                            Header = top, Footer = bottom,
                            Card = new Rectangle(width, y, cw, ch),
                            Video = new Rectangle((cw - vw) / 2, top + 2, vw, vh)
                        };
                        width += cw + gutter;
                        double score = Math.Sqrt((double)vw * vh);
                        sum += score;
                        smallest = Math.Min(smallest, score);
                    }
                    int offset = space.Left + (space.Width - width + gutter) / 2;
                    for (int i = start; i < end; i++) slots[i].Card.X += offset;
                }
                double total = sum + smallest * count * .45;
                if (total > best) { best = total; result = slots; }
            }
            return result;
        }
    }
}
