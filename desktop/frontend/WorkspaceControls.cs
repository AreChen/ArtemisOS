using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal static class DeskTheme
    {
        internal static readonly Color Base = Color.FromArgb(12,15,22), Panel = Color.FromArgb(20,24,35),
            Raised = Color.FromArgb(29,35,49), Hover = Color.FromArgb(40,48,68), Active = Color.FromArgb(38,46,83),
            Rule = Color.FromArgb(44,51,69), Edge = Color.FromArgb(60,70,92), Ink = Color.FromArgb(241,245,255),
            Muted = Color.FromArgb(158,171,197), Blue = Color.FromArgb(154,180,255), Mint = Color.FromArgb(87,220,177),
            Red = Color.FromArgb(255,154,156), Dim = Color.FromArgb(112,127,153);
        private static readonly Color[] markers={ Blue, Color.FromArgb(96,220,212),
            Color.FromArgb(211,163,255), Color.FromArgb(255,190,122) };
        internal static Color Marker(int id) { return markers[(id-1)%markers.Length]; }
        internal static int Px(double n, double scale) { return (int)Math.Round(n * scale); }

        internal static GraphicsPath Curve(Rectangle rect,int radius)
        {
            var p=new GraphicsPath();
            int d=Math.Max(1,Math.Min(Math.Min(rect.Width-1,rect.Height-1),2*radius));
            p.AddArc(rect.Left,rect.Top,d,d,180,90);
            p.AddArc(rect.Right-1-d,rect.Top,d,d,270,90);
            p.AddArc(rect.Right-1-d,rect.Bottom-1-d,d,d,0,90);
            p.AddArc(rect.Left,rect.Bottom-1-d,d,d,90,90);
            p.CloseFigure();
            return p;
        }

        internal static void Round(Graphics g,Color color,Rectangle rect,int r,Color? edge=null)
        {
            if (rect.Width<2 || rect.Height<2) return;
            using(var path=Curve(rect,r))
            using(var brush=new SolidBrush(color)) {
                g.FillPath(brush,path);
                if (edge.HasValue) using (var pen=new Pen(edge.Value)) g.DrawPath(pen,path);
            }
        }

        internal static void Dot(Graphics g,Color color,int x,int y,double scale)
        {
            float r=(float)(3*scale);
            using(var b=new SolidBrush(color)) g.FillEllipse(b,x-r,y-r,r*2,r*2);
        }

        internal static void TextAt(Graphics g,string text,Rectangle rect,Color ink,double size,bool bold,bool centered,
            string face="Microsoft YaHei UI")
        {
            if (String.IsNullOrEmpty(text) || rect.Width<1 || rect.Height<1) return;
            using(var font=new Font(face,(float)Math.Max(1,size),bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel)) {
                TextRenderer.DrawText(g,text,font,rect,ink,TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    (centered ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
            }
        }

        internal static void Icon(Graphics g,string kind,int x,int y,double scale,Color color)
        {
            string glyph;
            switch(kind) {
                case "open": glyph="\uE700"; break;
                case "close": glyph="\uE700"; break;
                case "grid": glyph="\uE8A9"; break;
                case "run": glyph="\uE768"; break;
                case "stop": glyph="\uE71A"; break;
                case "power": glyph="\uE7E8"; break;
                case "more": glyph="\uE712"; break;
                case "down": glyph="\uE70D"; break;
                case "add": glyph="\uE710"; break;
                case "eye": glyph="\uE890"; break;
                case "hide": glyph="\uED1A"; break;
                case "expand": glyph="\uE740"; break;
                case "shrink": glyph="\uE73F"; break;
                case "info": glyph="\uE946"; break;
                case "monitor": glyph="\uE7F4"; break;
                case "tune": glyph="\uE713"; break;
                case "trash": glyph="\uE74D"; break;
                case "video": glyph="\uE714"; break;
                case "apps": glyph="\uE71D"; break;
                case "cross": glyph="\uE711"; break;
                case "restart": glyph="\uE72C"; break;
                case "copy": glyph="\uE8C8"; break;
                case "cpu": glyph="\uE950"; break;
                case "fps": glyph="\uE916"; break;
                case "sim": glyph="\uE8EA"; break;
                case "next": glyph="\uE76C"; break;
                case "graphics": glyph="\uE91B"; break;
                case "rotate": glyph="\uE7AD"; break;
                case "back":
                case "home":
                case "recent":
                    // Match the three Android navigation keys on the single-device shell.
                    var state=g.Save();
                    g.TranslateTransform(x,y); g.ScaleTransform((float)scale,(float)scale);
                    using(var p=new Pen(color,1.55f) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round }) {
                        if(kind=="back") g.DrawLines(p,new[]{new Point(3,-6),new Point(-3,0),new Point(3,6)});
                        if(kind=="home") g.DrawEllipse(p,-6,-6,12,12);
                        if(kind=="recent") g.DrawRectangle(p,-5,-5,10,10);
                    }
                    g.Restore(state); return;
                default: return;
            }
            int r=Px(12,scale);
            TextAt(g,glyph,new Rectangle(x-r,y-r,r*2,r*2),color,(kind=="down" ? 10 : 14)*scale,false,true,"Segoe MDL2 Assets");
        }

        internal static ContextMenuStrip Menu(double scale,bool checks=false)
        {
            var menu=new ContextMenuStrip {
                BackColor=Raised, ForeColor=Ink, ShowImageMargin=false, ShowCheckMargin=checks,
                Padding=new Padding(4,5,4,5), Renderer=new DeskMenuRenderer()
            };
            var font=new Font("Microsoft YaHei UI",(float)(13*scale),FontStyle.Regular,GraphicsUnit.Pixel);
            menu.Font=font;
            menu.ItemAdded+=delegate(object sender,ToolStripItemEventArgs e) {
                if (!(e.Item is ToolStripSeparator)) e.Item.Padding=new Padding(6,Px(5,scale),6,Px(5,scale));
            };
            menu.Disposed+=delegate { font.Dispose(); };
            return menu;
        }

        private sealed class DeskMenuRenderer : ToolStripSystemRenderer
        {
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                if(e.Item.Selected && e.Item.Enabled)
                    Round(e.Graphics,Hover,new Rectangle(Point.Empty,e.Item.Size),6);
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor=e.Item.Enabled ? Ink : Muted;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using(var p=new Pen(Edge)) e.Graphics.DrawRectangle(p,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
            }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                using(var p=new Pen(Edge)) e.Graphics.DrawLine(p,6,e.Item.Height/2,e.Item.Width-6,e.Item.Height/2);
            }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                TextAt(e.Graphics,"\uE73E",e.ImageRectangle,Blue,e.ImageRectangle.Height*.8,false,true,"Segoe MDL2 Assets");
            }
        }
    }

    internal sealed class DeskButton : Button
    {
        internal string Symbol;
        internal bool Accent, Active, Subtle, Danger, AlignStart;
        internal double ScaleFactor=1;
        private bool hovered,pressed;
        internal Action<Graphics> Content;
        internal DeskButton(string symbol,string text,string name,Action action)
        {
            Text=text; Symbol=symbol; AccessibleName=name;
            FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false; Cursor=Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
            Click+=delegate { action(); };
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered=true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered=pressed=false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed=true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed=false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var parent=Parent is InstanceManager ? DeskTheme.Panel : Parent.BackColor;
            if (Parent is DeskPanel && parent==DeskTheme.Base) {
                var state=g.Save();
                g.TranslateTransform(-Left,-Top);
                using (var paint=new PaintEventArgs(g,Bounds)) InvokePaint(Parent,paint);
                g.Restore(state);
            } else g.Clear(parent);
            var s=ScaleFactor;
            bool bright=hovered && Enabled;
            Color fill=Active ? DeskTheme.Active : Subtle ? parent : DeskTheme.Raised;
            Color ink=Active ? DeskTheme.Blue : Subtle ? DeskTheme.Muted : DeskTheme.Ink;
            if(bright) { fill=DeskTheme.Hover; ink=DeskTheme.Ink; }
            if(Danger) {
                ink=bright ? DeskTheme.Red : Subtle ? DeskTheme.Muted : DeskTheme.Red;
                if (bright) fill=Color.FromArgb(68,40,54);
            }
            if(!Enabled) ink=DeskTheme.Dim;
            int radius=DeskTheme.Px(8,s);
            if(Accent && Enabled) {
                ink=Color.White;
                using(var path=DeskTheme.Curve(ClientRectangle,radius))
                using(var brush=new LinearGradientBrush(ClientRectangle,
                    bright ? Color.FromArgb(91,146,255) : Color.FromArgb(65,121,251),
                    bright ? Color.FromArgb(117,108,255) : Color.FromArgb(92,86,231),15f)) {
                    g.FillPath(brush,path);
                    using(var pen=new Pen(Color.FromArgb(75,255,255,255))) g.DrawPath(pen,path);
                }
            } else if(!Subtle || bright || Active) {
                Color? border=Subtle && !Active ? (Color?)null : Active ? Color.FromArgb(62,80,139) :
                    bright ? DeskTheme.Edge : DeskTheme.Rule;
                DeskTheme.Round(g,fill,ClientRectangle,radius,border);
            }
            if(pressed && Enabled) DeskTheme.Round(g,Color.FromArgb(50,0,0,0),ClientRectangle,radius);
            bool icon=!String.IsNullOrEmpty(Symbol), arrow=Symbol=="down";
            int gap=DeskTheme.Px(22,s);
            int offset=AlignStart ? DeskTheme.Px(42,s) : icon && !arrow ? gap : 0;
            if(icon) {
                int x=Text.Length==0 ? Width/2 : arrow ? Width-DeskTheme.Px(16,s) :
                    AlignStart ? DeskTheme.Px(21,s) : (Width-DeskTheme.Px(Text.Length*13+22,s))/2+DeskTheme.Px(7,s);
                DeskTheme.Icon(g,Symbol,x,Height/2,s,ink);
            }
            DeskTheme.TextAt(g,Text,new Rectangle(offset,0,Width-offset-(arrow?gap:0),Height),ink,
                13*s,Accent || Active,!AlignStart);
            if(Content!=null) Content(g);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3),ink,fill);
        }
    }

    internal sealed class DeskPanel : Panel
    {
        internal DeskPanel(Color back)
        {
            BackColor=back;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
        }
    }
}
