using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace InkstoneSetup {
internal static class OnDemandPreparation {
    internal static string Resolve(string app,bool forcePrivate) {
        if(!OnDemandComponents.Enabled(app))return RuntimeSupport.Resolve(app,forcePrivate);
        string runtime=null;Exception failure=null;bool finished=false;
        using(var cancellation=new CancellationTokenSource())using(var context=new ApplicationContext())using(var dispatch=new Control())using(var form=new Form()) {
            form.Text="准备墨阅阅读环境";form.ClientSize=new Size(500,175);form.StartPosition=FormStartPosition.CenterScreen;form.FormBorderStyle=FormBorderStyle.FixedDialog;form.MaximizeBox=false;form.MinimizeBox=false;form.Font=new Font("Microsoft YaHei UI",10);form.BackColor=Color.FromArgb(245,247,245);
            var label=new Label{Text="正在检查本机组件…",Location=new Point(25,25),Size=new Size(450,54)};form.Controls.Add(label);
            var progress=new ProgressBar{Location=new Point(25,90),Size=new Size(450,8),Style=ProgressBarStyle.Marquee};form.Controls.Add(progress);
            var cancel=new Button{Text="取消",Location=new Point(375,121),Size=new Size(100,31)};form.Controls.Add(cancel);
            cancel.Click+=delegate{cancel.Enabled=false;label.Text="正在取消，请稍候…";cancellation.Cancel();};
            form.FormClosing+=delegate(object sender,FormClosingEventArgs e){if(!finished){e.Cancel=true;cancellation.Cancel();label.Text="正在取消，请稍候…";}};
            var handle=dispatch.Handle;
            Action<int,string> report=delegate(int percent,string message){dispatch.BeginInvoke(new Action(delegate{if(finished)return;label.Text=message;progress.Style=percent<0?ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;if(percent>=0)progress.Value=Math.Min(100,percent);if(!form.Visible)form.Show();}));};
            var task=Task.Run(delegate{
                try { OnDemandComponents.EnsureWebView(app,report,cancellation.Token);runtime=RuntimeSupport.Resolve(app,forcePrivate,report,cancellation.Token);RuntimeSupport.RegisterPreparedRuntime(app,runtime); }
                catch(Exception ex){failure=ex;}
                finally{dispatch.BeginInvoke(new Action(delegate{finished=true;form.Close();context.ExitThread();}));}
            });
            Application.Run(context);task.GetAwaiter().GetResult();
        }
        if(failure!=null)throw failure;return runtime;
    }
}
}
