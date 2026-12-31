using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal sealed partial class InstanceManager
    {
        private DeskButton minimizeButton, maximizeButton, closeButton;
        private DeskPanel leftGrip, captionRule;
        private bool clipCorners;
        private Size roundedSize;
        private int roundedRadius;

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorLimits
        {
            internal Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")]
        private static extern int ReadStyle(IntPtr hwnd,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongW")]
        private static extern int WriteStyle(IntPtr hwnd,int index,int value);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,int flags);

        private void InitializeChrome()
        {
            FormBorderStyle=FormBorderStyle.None;
            HandleCreated+=delegate {
                // Keep native sizing, snapping, minimize and maximize without adding a caption.
                // Setting this on the HWND rather than CreateParams prevents WinForms from
                // adding the standard frame dimensions every time the window is restored.
                WriteStyle(Handle,-16,ReadStyle(Handle,-16)|0x000F0000);
                SetWindowPos(Handle,IntPtr.Zero,0,0,0,0,0x0037); // FRAMECHANGED, no move/size/z-order/activation
                NativeDisplay.StyleShell(Handle);
                int noOutline=-2; // DWMWA_COLOR_NONE
                clipCorners=DwmSetWindowAttribute(Handle,34,ref noOutline,4)<0;
                ApplyCorners();
            };
        }

        private void ApplyCorners()
        {
            if (!clipCorners || WindowState==FormWindowState.Minimized) return;
            if (WindowState==FormWindowState.Maximized) {
                Region=null;
                roundedSize=Size.Empty;
                return;
            }
            int radius=D(11);
            if (ClientSize==roundedSize && radius==roundedRadius) return;
            roundedSize=ClientSize;
            roundedRadius=radius;
            using (var outline=DeskTheme.Curve(new Rectangle(0,0,ClientSize.Width+1,ClientSize.Height+1),radius))
                Region=new Region(outline);
        }

        private DeskButton CaptionButton(string label,string glyph,Action action)
        {
            var button=ButtonAt(this,"","",label,action);
            button.Subtle=true;
            bool hover=false;
            button.MouseEnter+=delegate { hover=true; };
            button.MouseLeave+=delegate { hover=false; };
            button.Content=delegate(Graphics g) {
                string symbol=button==maximizeButton && WindowState==FormWindowState.Maximized ? "\uE923" : glyph;
                var ink=hover ? (button.Danger ? DeskTheme.Red : DeskTheme.Ink) : DeskTheme.Muted;
                DeskTheme.TextAt(g,symbol,button.ClientRectangle,ink,11*Zoom,false,true,"Segoe MDL2 Assets");
            };
            return button;
        }

        private void CreateWindowButtons()
        {
            minimizeButton=CaptionButton("最小化","\uE921",delegate { WindowState=FormWindowState.Minimized; });
            maximizeButton=CaptionButton("最大化","\uE922",delegate {
                WindowState=WindowState==FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            });
            closeButton=CaptionButton("关闭工作台","\uE8BB",Close);
            closeButton.Danger=true;
            captionRule=new DeskPanel(DeskTheme.Rule);
            Controls.Add(captionRule);
            // The sidebar is flush with the left edge and would consume WM_NCHITTEST.
            leftGrip=new DeskPanel(DeskTheme.Panel) { Cursor=Cursors.SizeWE };
            leftGrip.MouseDown+=delegate(object sender,MouseEventArgs e) {
                if (e.Button!=MouseButtons.Left) return;
                leftGrip.Capture=false;
                var p=leftGrip.PointToScreen(e.Location);
                NativeDisplay.PostMessage(Handle,0x00A1,new IntPtr(10),new IntPtr((p.X&0xffff)|(p.Y<<16))); // HTLEFT
            };
            Controls.Add(leftGrip);
            leftGrip.BringToFront();
        }

        private int LayoutWindowButtons(int w,int headingHeight)
        {
            int x=w-D(114),size=D(34),y=(headingHeight-size)/2;
            bool maximized=WindowState==FormWindowState.Maximized;
            string caption=maximized ? "还原" : "最大化";
            if (maximizeButton.AccessibleName!=caption) {
                maximizeButton.AccessibleName=caption;
                Hint(maximizeButton,caption);
                maximizeButton.Invalidate();
            }
            minimizeButton.SetBounds(x,y,size,size);
            maximizeButton.SetBounds(x+D(36),y,size,size);
            closeButton.SetBounds(x+D(72),y,size,size);
            captionRule.SetBounds(x-D(6),(headingHeight-D(20))/2,1,D(20));
            leftGrip.Visible=!maximized;
            leftGrip.SetBounds(0,headingHeight,D(4),Math.Max(1,ClientSize.Height-headingHeight-foot));
            ApplyCorners();
            return x-D(16);
        }

        private int ChromeHit(Point p)
        {
            if (WindowState!=FormWindowState.Maximized) {
                int edge=D(6);
                bool left=p.X<edge, right=p.X>=ClientSize.Width-edge;
                bool above=p.Y<edge, below=p.Y>=ClientSize.Height-edge;
                if (above) return left ? 13 : right ? 14 : 12;
                if (below) return left ? 16 : right ? 17 : 15;
                if (left || right) return left ? 10 : 11;
            }
            if (p.Y>=top) return 1;
            foreach (Control c in Controls) if (c.Visible && c.Bounds.Contains(p)) return 1;
            return 2; // HTCAPTION for the logo, title and unused header space
        }

        private bool ChromeMessage(ref Message m)
        {
            switch(m.Msg) {
                case 0x0083: // WM_NCCALCSIZE
                    m.Result=IntPtr.Zero;
                    return true;
                case 0x0084: // WM_NCHITTEST, including screens left of the primary display
                    long xy=m.LParam.ToInt64();
                    m.Result=new IntPtr(ChromeHit(PointToClient(new Point((short)xy,(short)(xy>>16)))));
                    return true;
                case 0x02E0: // WM_DPICHANGED: this form uses AutoScaleMode.None
                    if (m.LParam==IntPtr.Zero || WindowState!=FormWindowState.Normal) return false;
                    var box=(NativeDisplay.NativeRect)Marshal.PtrToStructure(m.LParam,typeof(NativeDisplay.NativeRect));
                    displayChanged=true;
                    SetBounds(box.Left,box.Top,box.Right-box.Left,box.Bottom-box.Top);
                    m.Result=IntPtr.Zero;
                    return true;
                case 0x0024: // WM_GETMINMAXINFO, retain WinForms minimum tracking size
                    base.WndProc(ref m);
                    var screen=Screen.FromHandle(m.HWnd);
                    var work=screen.WorkingArea;
                    var limits=(MonitorLimits)Marshal.PtrToStructure(m.LParam,typeof(MonitorLimits));
                    limits.MaxPosition=new Point(work.Left-screen.Bounds.Left,work.Top-screen.Bounds.Top);
                    limits.MaxSize=new Point(work.Width,work.Height);
                    Marshal.StructureToPtr(limits,m.LParam,false);
                    return true;
            }
            return false;
        }
    }
}
