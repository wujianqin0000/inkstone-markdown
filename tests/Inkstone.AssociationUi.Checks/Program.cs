using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Inkstone;

internal static class Program
{
    static readonly List<string> checks=[];
    static void Check(bool value,string label){if(!value)throw new Exception(label);checks.Add(label);Console.WriteLine("PASS "+label);}
    static FieldInfo Field(string name)=>typeof(MainWindow).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!;
    static Task Call(MainWindow window,string name)=>(Task)typeof(MainWindow).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null)!;
    static void PumpUntil(Func<bool> finished)
    {
        var deadline=Stopwatch.StartNew();
        while(!finished())
        {
            if(deadline.Elapsed>TimeSpan.FromSeconds(10))throw new TimeoutException("UI association check timed out");
            var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);Thread.Sleep(2);
        }
    }
    static void Wait(Task task){PumpUntil(()=>task.IsCompleted);task.GetAwaiter().GetResult();}
    static void Activate(MainWindow window)=>typeof(Window).GetMethod("OnActivated",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[EventArgs.Empty]);
    [STAThread]static int Main(string[] args)
    {
        var output=Path.GetFullPath(args[0]);Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("INKSTONE_DATA_DIR",Path.Combine(output,"profile"));
        var application=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var native=typeof(MainWindow).Assembly.GetType("InkstoneSetup.FileAssociations",true)!;
        var queryNative=native.GetMethod("QueryCurrentDefault",BindingFlags.NonPublic|BindingFlags.Static)!;
        var realBefore=(string?)queryNative.Invoke(null,[".md"]);
        Check((string?)queryNative.Invoke(null,[".exe"])=="exefile","shared Windows effective-default query works under .NET 10");
        int selected=0,attempts=0,settings=0,queries=0;
        bool updateOnAttempt=true,reportedSuccess=true,throwAttempt=false,throwQuery=false,confirmInSettings=false;
        var constructor=typeof(MainWindow).GetConstructor(BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(string[]),typeof(Func<bool>),typeof(Func<bool>),typeof(Action)],null)!;
        var window=(MainWindow)constructor.Invoke([Array.Empty<string>(),(Func<bool>)(()=>{Interlocked.Increment(ref queries);if(throwQuery)throw new IOException("controlled query failure");return Volatile.Read(ref selected)==1;}),(Func<bool>)(()=>{Interlocked.Increment(ref attempts);Thread.Sleep(25);if(throwAttempt)throw new IOException("controlled assignment failure");if(updateOnAttempt)Volatile.Write(ref selected,1);return reportedSuccess;}),(Action)(()=>{settings++;if(confirmInSettings)Volatile.Write(ref selected,1);})]);
        // Association tests do not need to start WebView2, parse documents or contact update servers.
        var loaded=(RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler),window,typeof(MainWindow).GetMethod("Window_Loaded",BindingFlags.NonPublic|BindingFlags.Instance)!);
        window.Loaded-=loaded;window.ShowActivated=false;window.ShowInTaskbar=false;window.Opacity=0;window.Width=1100;window.Height=640;
        var button=(Button)window.FindName("DefaultAssociationButton");var status=(TextBlock)window.FindName("Status");
        try
        {
            window.Show();Wait(Call(window,"RefreshDefaultAssociationAsync"));
            Check(button.Visibility==Visibility.Visible&&button.IsEnabled,"non-default installation shows the in-app default button");
            window.UpdateLayout();var dock=(DockPanel)button.Parent;var menu=dock.Children.OfType<Menu>().Single();
            var buttonRect=button.TransformToAncestor(dock).TransformBounds(new Rect(button.RenderSize));var menuRect=menu.TransformToAncestor(dock).TransformBounds(new Rect(menu.RenderSize));
            Check(button.ActualWidth>0&&buttonRect.Right<=dock.ActualWidth+.5&&menuRect.Right<=buttonRect.Left+.5,"default button fits beside menus at the minimum window width");
            Volatile.Write(ref selected,1);Wait(Call(window,"RefreshDefaultAssociationAsync"));Check(button.Visibility==Visibility.Collapsed,"already default hides the button completely");
            Volatile.Write(ref selected,0);Activate(window);PumpUntil(()=>button.Visibility==Visibility.Visible);Check(true,"returning to the app detects a changed default and shows the button again");
            var first=Call(window,"SetDefaultAssociationAsync");var duplicate=Call(window,"SetDefaultAssociationAsync");Wait(Task.WhenAll(first,duplicate));
            Check(attempts==1&&settings==0&&button.Visibility==Visibility.Collapsed&&status.Text.Contains("已确认"),"automatic success hides the button without opening Settings and ignores double activation");
            Volatile.Write(ref selected,0);updateOnAttempt=false;reportedSuccess=true;Wait(Call(window,"RefreshDefaultAssociationAsync"));Wait(Call(window,"SetDefaultAssociationAsync"));
            Check(settings==1&&button.Visibility==Visibility.Visible,"actual query overrides a misleading successful assignment return value");
            throwAttempt=true;Wait(Call(window,"SetDefaultAssociationAsync"));Check(settings==2&&button.Visibility==Visibility.Visible,"assignment errors retain the button and offer system confirmation");throwAttempt=false;
            Volatile.Write(ref selected,1);Activate(window);PumpUntil(()=>button.Visibility==Visibility.Collapsed);Check(true,"returning after manual confirmation hides the button");
            Volatile.Write(ref selected,0);Wait(Call(window,"RefreshDefaultAssociationAsync"));confirmInSettings=true;Wait(Call(window,"SetDefaultAssociationAsync"));Check(settings==3&&button.Visibility==Visibility.Collapsed,"a completed Settings confirmation is reflected by the final recheck");confirmInSettings=false;
            throwQuery=true;Wait(Call(window,"RefreshDefaultAssociationAsync"));Check(button.Visibility==Visibility.Visible,"unknown association keeps a usable settings entry without showing a dialog");throwQuery=false;
            Field("busy").SetValue(window,true);var attemptsBefore=attempts;Wait(Call(window,"SetDefaultAssociationAsync"));Check(attempts==attemptsBefore,"default changes are blocked during another document operation");Field("busy").SetValue(window,false);
            Check((string?)queryNative.Invoke(null,[".md"])==realBefore,"actual md default was not changed by UI tests");
            File.WriteAllText(Path.Combine(output,"report.json"),JsonSerializer.Serialize(new{status="passed",checks,version="1.0.8",actualMdDefaultChanged=false,systemSettingsOpened=false,webViewStarted=false,published=false},new JsonSerializerOptions{WriteIndented=true}));
        }
        finally{Field("closingApproved").SetValue(window,true);window.Close();application.Shutdown();}
        return 0;
    }
}
