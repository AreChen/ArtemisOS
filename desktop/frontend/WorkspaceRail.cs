using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal sealed partial class InstanceManager
    {
        private readonly DeskPanel divider=new DeskPanel(DeskTheme.Base) {
            AccessibleName="调整设备栏宽度", AccessibleRole=AccessibleRole.Separator, Cursor=Cursors.SizeWE, TabStop=true };
        private string WidthPath { get { return Path.Combine(Root,"data","workspace-width.txt"); } }

        private void CreateDivider()
        {
            try {
                int number;
                if (File.Exists(WidthPath) && Int32.TryParse(File.ReadAllText(WidthPath),out number) &&
                    (number==66 || (number>=178 && number<=360))) {
                    railPreference=number;
                    if (number!=66) expandedWidth=number;
                }
            } catch(IOException) { } catch(UnauthorizedAccessException) { }

            Controls.Add(divider);
            Hint(divider,"拖动调整宽度，双击恢复自动布局");
            int origin=0, startWidth=0;
            bool hover=false;
            divider.Paint+=delegate(object sender,PaintEventArgs e) {
                bool highlight=hover || divider.Capture;
                using (var p=new Pen(highlight ? DeskTheme.Blue : DeskTheme.Rule)) e.Graphics.DrawLine(p,0,0,0,divider.Height);
                int grip=D(34);
                DeskTheme.Round(e.Graphics,highlight ? DeskTheme.Blue : DeskTheme.Edge,
                    new Rectangle(D(2),(divider.Height-grip)/2,Math.Max(3,D(3)),grip),D(2));
            };
            divider.MouseEnter+=delegate { hover=true; divider.Invalidate(); };
            divider.MouseLeave+=delegate { hover=false; divider.Invalidate(); };
            divider.MouseDown+=delegate(object sender,MouseEventArgs e) {
                if(e.Button!=MouseButtons.Left) return;
                origin=divider.PointToScreen(e.Location).X;
                startWidth=side;
                divider.Capture=true;
            };
            divider.MouseMove+=delegate(object sender,MouseEventArgs e) {
                if (!divider.Capture || e.Button!=MouseButtons.Left) return;
                int next=startWidth+divider.PointToScreen(e.Location).X-origin;
                SetRailWidth((int)Math.Round(next/Zoom));
            };
            divider.MouseUp+=delegate(object sender,MouseEventArgs e) {
                if(e.Button==MouseButtons.Left) { divider.Capture=false; SaveRailWidth(); }
            };
            divider.DoubleClick+=delegate { railPreference=null; expandedWidth=208; Reflow(); SaveRailWidth(); };
        }

        private void SaveRailWidth()
        {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(WidthPath));
                File.WriteAllText(WidthPath,(railPreference ?? 0).ToString());
            } catch (IOException) { Notify("设备栏宽度仅本次生效"); }
              catch (UnauthorizedAccessException) { Notify("设备栏宽度仅本次生效"); }
        }

        internal void SetRailWidth(int logicalPixels)
        {
            int width=logicalPixels<124 ? 66 : Math.Max(178,Math.Min(360,logicalPixels));
            if (width==railPreference) return;
            if(width!=66) expandedWidth=width;
            railPreference=width;
            Reflow();
        }

        private void LayoutRailWidth(int w,int h)
        {
            bool autoCompact=active>=3 && w-D(208)<1.78*(h-D(180))+D(48);
            int requested=railPreference ?? (autoCompact ? 66 : 208);
            Compact=requested==66;
            int maximum=Math.Max(D(178),w-D(SelectedId>0 ? 660 : 566));
            side=Math.Min(D(requested),maximum);
        }
    }
}
