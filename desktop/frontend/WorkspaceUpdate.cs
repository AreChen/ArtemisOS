using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal sealed partial class InstanceManager
    {
        private void CheckWorkspaceUpdate()
        {
            using (var dialog = new WorkspaceUpdate(Root,version,Zoom,CanInstallUpdate)) {
                if (dialog.ShowDialog(this)==DialogResult.OK) Close();
            }
        }

        private bool CanInstallUpdate()
        {
            UpdateDevices();
            if (batching || closing || active!=0) return false;
            for (int i=1;i<=InstanceHost.Limit;i++)
                if (InstanceHost.Running(InstanceHost.Home(Root,i))) return false;
            return true;
        }
    }

    internal sealed class WorkspaceUpdate : Form
    {
        internal sealed class Reply
        {
            public string error { get; set; }
            public string target { get; set; }
            public string digest { get; set; }
            public string notes { get; set; }
            public string stage { get; set; }
            public long bytes { get; set; }
        }
        private readonly string root;
        private readonly Func<bool> idle;
        private readonly Label title, caption;
        private readonly TextBox details;
        private readonly DeskButton install, cancel;
        private readonly ProgressBar progress;
        private Reply offer;
        private bool downloading;

        internal WorkspaceUpdate(string root,string version,double zoom,Func<bool> idle)
        {
            this.root=root; this.idle=idle;
            Text="ArtemisOS 17 更新";
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MinimizeBox=MaximizeBox=ShowInTaskbar=false;
            ShowIcon=false;
            StartPosition=FormStartPosition.CenterParent;
            AutoScaleMode=AutoScaleMode.None;
            BackColor=DeskTheme.Panel;
            Func<int,int> d=n=>DeskTheme.Px(n,zoom);
            ClientSize=new Size(d(464),d(304));
            Font=new Font("Microsoft YaHei UI",d(13),GraphicsUnit.Pixel);
            caption=new Label { Text="ARTEMIS OS  17     /     当前版本  "+version, ForeColor=DeskTheme.Blue };
            caption.SetBounds(d(24),d(20),d(416),d(24));
            title=new Label { ForeColor=DeskTheme.Ink,Font=new Font(Font.FontFamily,d(20),FontStyle.Bold,GraphicsUnit.Pixel) };
            title.SetBounds(d(24),d(48),d(416),d(36));
            details=new TextBox { ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,
                ForeColor=DeskTheme.Ink,BackColor=BackColor,AccessibleName="更新说明",TabStop=true };
            details.SetBounds(d(24),d(92),d(416),d(122));
            progress=new ProgressBar {Style=ProgressBarStyle.Marquee,MarqueeAnimationSpeed=25};
            progress.SetBounds(d(24),d(224),d(416),d(4));
            install=new DeskButton("","重新检查","重新检查",delegate { Run(); }) { Accent=true,ScaleFactor=zoom };
            cancel=new DeskButton("","关闭","关闭",Close) { ScaleFactor=zoom };
            install.SetBounds(d(296),d(246),d(144),d(36));
            cancel.SetBounds(d(192),d(246),d(94),d(36));
            Controls.AddRange(new Control[]{caption,title,details,progress,install,cancel});
            CancelButton=cancel;
            FormClosing+=delegate(object s,FormClosingEventArgs e) { if (downloading) e.Cancel=true; };
            Shown+=delegate { Run(); };
        }

        private ProcessStartInfo Helper(bool capture,params string[] args)
        {
            string script=Path.Combine(root,@"update\frontend\workspace-update.ps1");
            if (!File.Exists(script)) throw new IOException("未找到工作台更新组件，请使用完整安装包修复。");
            string[] prefix={"-NoLogo","-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script};
            var full=new string[prefix.Length+args.Length];
            prefix.CopyTo(full,0); args.CopyTo(full,prefix.Length);
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),CommandLine.Join(full)) {
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=capture,
                RedirectStandardError=capture
            };
            if(capture) info.StandardOutputEncoding=Encoding.UTF8;
            return info;
        }

        internal Reply Request(string expected)
        {
            var info=expected==null ? Helper(true,"-Mode","Check") : Helper(true,"-Mode","Stage","-Expected",expected);
            using(var proc=Process.Start(info)) {
                var errors=proc.StandardError.ReadToEndAsync();
                string json=proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                if(String.IsNullOrWhiteSpace(json) || errors.Result.Length!=0)
                    throw new IOException("更新组件未正常运行，请检查 Windows PowerShell 是否可用。");
                var result=new JavaScriptSerializer().Deserialize<Reply>(json);
                if(!String.IsNullOrEmpty(result.error)) throw new IOException(result.error);
                if(proc.ExitCode!=0) throw new IOException("更新组件异常退出。");
                return result;
            }
        }

        private async void Run()
        {
            bool apply=offer!=null;
            try {
                if(apply && !idle()) {
                    MessageBox.Show(this,"请先保存工作并停止所有实例，包括后台和独立窗口。不会自动中断正在运行的任务。",Text);
                    return;
                }
                downloading=apply;
                install.Enabled=false; cancel.Enabled=!apply;
                progress.Visible=true;
                title.Text=apply ? "正在下载并校验更新" : "正在检查更新";
                details.Text=apply ? "下载完成后会关闭并重新打开工作台。请勿启动实例或关闭电脑。" : "正在获取并验证签名清单…";
                string expected=apply ? offer.digest : null;
                Reply result=await Task.Run(()=>Request(expected));
                if(IsDisposed || Disposing) return;
                if(!apply) {
                    if(String.IsNullOrEmpty(result.target)) {
                        title.Text="已是最新版本";
                        details.Text="此安装目录中的所有实例共用当前版本。";
                    } else {
                        offer=result;
                        title.Text="可更新至 "+result.target;
                        details.Text=String.Format("下载约 {0:0.##} MB · 更新所有实例，保留应用和数据\r\n安装前请停止全部实例，完成后工作台将重新打开。\r\n\r\n{1}",
                            Math.Max(.01,result.bytes/1048576.0),result.notes);
                    }
                    return;
                }
                if(!idle()) throw new IOException("有实例正在运行，已取消安装。请停止后重试。");
                using(var owner=Process.GetCurrentProcess())
                using(var helper=Process.Start(Helper(false,"-Mode","Apply","-StageName",result.stage,
                    "-Expected",expected,"-OwnerId",owner.Id.ToString(),"-OwnerTicks",owner.StartTime.ToUniversalTime().Ticks.ToString()))) {
                    if(helper==null) throw new IOException("无法启动安装组件。");
                }
                downloading=false;
                DialogResult=DialogResult.OK;
            } catch(Exception ex) {
                if(IsDisposed || Disposing) return;
                offer=null; title.Text=apply ? "更新未完成" : "无法检查更新";
                details.Text=ex.Message;
            } finally {
                downloading=false;
                if(!IsDisposed && !Disposing) {
                    progress.Visible=false;
                    install.Text=install.AccessibleName=offer==null ? "重新检查" : "下载并安装";
                    cancel.Enabled=install.Enabled=true;
                }
            }
        }
    }
}
