using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Inkstone;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
 static readonly List<string> checks=[];
 static readonly Type images=typeof(MainWindow).Assembly.GetType("Inkstone.ClipboardImages",true)!;
 static object? Static(string name,params object?[] args)=>images.GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,args);
 static FieldInfo Field(string name)=>typeof(MainWindow).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!;
 static object? Call(MainWindow window,string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,args);
 static void Check(bool value,string label){if(!value)throw new Exception(label);checks.Add(label);Console.WriteLine("PASS "+label);}
 static void Pump(Func<bool> done){var watch=Stopwatch.StartNew();while(!done()){if(watch.Elapsed.TotalSeconds>40)throw new TimeoutException("Clipboard UI test timed out");var frame=new DispatcherFrame();Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>frame.Continue=false));Dispatcher.PushFrame(frame);Thread.Sleep(2);}}
 static void Wait(Task task){Pump(()=>task.IsCompleted);task.GetAwaiter().GetResult();}
 static void Failure(Action action,string label){try{action();}catch(Exception ex) when(ex is IOException or TargetInvocationException){Check(true,label);return;}throw new Exception(label);}
 [STAThread]static int Main(string[] args)
 {
  var root=Path.GetFullPath(args[0]);Directory.CreateDirectory(root);Environment.SetEnvironmentVariable("INKSTONE_DATA_DIR",Path.Combine(root,"profile"));
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
  var pixels=new byte[120*60*4];for(int i=0;i<pixels.Length;i+=4){pixels[i]=30;pixels[i+1]=80;pixels[i+2]=230;pixels[i+3]=128;}
  var bitmap=BitmapSource.Create(120,60,96,96,PixelFormats.Bgra32,null,pixels,480);bitmap.Freeze();
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var png=new MemoryStream();encoder.Save(png);var pngBytes=png.ToArray();png.Position=5;
  var data=new DataObject();data.SetData("PNG",png,false);data.SetData(DataFormats.UnicodeText,"not the screenshot",false);data.SetData(DataFormats.Bitmap,bitmap);
  Check((bool)Static("ContainsImage",data)!,"PNG screenshot is recognized even when clipboard also contains text");
  var read=(BitmapSource)Static("Read",data)!;Check(read.IsFrozen&&read.PixelWidth==120&&png.Position==5,"PNG is captured independently and the clipboard stream position is preserved");
  var transparent=new FormatConvertedBitmap(read,PixelFormats.Bgra32,null,0);var sample=new byte[4];transparent.CopyPixels(new Int32Rect(0,0,1,1),sample,4,0);Check(sample[3]==128,"PNG screenshot transparency is preserved");
  var native=new DataObject();native.SetData(DataFormats.Bitmap,bitmap);Check(((BitmapSource)Static("Read",native)!).PixelWidth==120,"native Bitmap screenshot representation is supported");
  var alphaZero=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,new byte[]{0,0,240,0},4);var dib=new DataObject();dib.SetData(DataFormats.Bitmap,alphaZero);var opaque=new FormatConvertedBitmap((BitmapSource)Static("Read",dib)!,PixelFormats.Bgra32,null,0);opaque.CopyPixels(sample,4,0);Check(sample[2]==240&&sample[3]==255,"unused DIB alpha does not make a screenshot invisible");
  var broken=new DataObject();broken.SetData("PNG",new byte[]{1,2},false);broken.SetData(DataFormats.Bitmap,bitmap);Check(((BitmapSource)Static("Read",broken)!).PixelHeight==60,"invalid optional PNG falls back to the bitmap");
  var text=new DataObject(DataFormats.UnicodeText,"plain text");Check(!(bool)Static("ContainsImage",text)!,"plain text is not intercepted as an image");
  var huge=new DataObject();huge.SetData("PNG",new byte[20*1024*1024+1],false);Failure(()=>Static("Read",huge),"oversized image is rejected before writing any file");
  var ctor=typeof(MainWindow).GetConstructor(BindingFlags.NonPublic|BindingFlags.Instance,null,[typeof(string[]),typeof(Func<bool>),typeof(Func<bool>),typeof(Action)],null)!;
  var window=(MainWindow)ctor.Invoke([Array.Empty<string>(),(Func<bool>)(()=>true),(Func<bool>)(()=>true),(Action)(()=>{})]);
  var loaded=(RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler),window,typeof(MainWindow).GetMethod("Window_Loaded",BindingFlags.NonPublic|BindingFlags.Instance)!);window.Loaded-=loaded;
  Field("readClipboard").SetValue(window,(Func<IDataObject?>)(()=>data));window.ShowActivated=false;window.ShowInTaskbar=false;window.Opacity=0;
  var editor=(TextBox)window.FindName("Editor");var status=(TextBlock)window.FindName("Status");var preview=new PreviewController((WebView2)window.FindName("Preview"));
  try
  {
   window.Show();Wait(preview.InitializeAsync());Field("preview").SetValue(window,preview);Field("initialized").SetValue(window,true);
   var folder=Path.Combine(root,"中文 空格 (#%)");Directory.CreateDirectory(folder);
   var source=Path.Combine(folder,"笔记 (A)#%.md");
   Field("baseDirectory").SetValue(window,folder);editor.Text="before SELECT after";editor.IsUndoEnabled=false;editor.IsUndoEnabled=true;Call(window,"SetEditingMode",true,false);window.UpdateLayout();editor.Select(7,6);
   void Paste(){ApplicationCommands.Paste.Execute(null,editor);Pump(()=>!(bool)Field("busy").GetValue(window)!);}
   Check(ApplicationCommands.Paste.CanExecute(null,editor),"image paste is enabled in an untitled editor");
   Paste();
   var first=editor.Text;
   Check(first.Contains("![截图](<")&&!first.Contains("SELECT")&&first.StartsWith("before ")&&!first.Contains("base64"),"untitled paste replaces selection with a compact image marker");
   Check(Field("filePath").GetValue(window)==null&&!Directory.EnumerateFileSystemEntries(folder).Any(),"paste requires no save prompt or image directory");
   var draft=preview.RenderAsync(first,folder);Wait(draft);
   Check(draft.Result.Images.Length==1&&draft.Result.Warnings.Length==0,"real WebView resolves an unsaved screenshot");
   editor.Undo();Check(editor.Text=="before SELECT after","one Undo reverses the paste");editor.Redo();Check(editor.Text==first,"Redo restores the image");
   Paste();var beforeSave=editor.Text;
   Check(beforeSave.Split("![截图]").Length==3,"multiple images can be pasted before the first save");
   Call(window,"SetEditingMode",false,false);Check(!ApplicationCommands.Paste.CanExecute(null,editor),"reading mode prevents image paste");Call(window,"SetEditingMode",true,false);
   Wait((Task)Call(window,"SaveToPathAsync",source)!);
   var disk=File.ReadAllText(source);
   Wait(ShareChecks.RunAsync(window, preview, beforeSave, disk, source, root, Check));
   Wait(HtmlShareChecks.RunAsync(preview,beforeSave,folder,Check));
   Check(disk.Split("data:image/png;base64,").Length==3&&!disk.Contains("inkstone-png-")&&Directory.GetFileSystemEntries(folder).Length==1,"first save writes only Markdown containing both PNG data URLs");
   var copied=new DataObject(DataFormats.UnicodeText,beforeSave);
   editor.SelectAll();editor.RaiseEvent(new DataObjectCopyingEventArgs(copied,false));
   Check(copied.GetData(DataFormats.UnicodeText) as string==disk,"copying Markdown includes the actual image data");
   var pasteText=new DataObjectPastingEventArgs(copied,false,DataFormats.UnicodeText);editor.RaiseEvent(pasteText);
   Check(!((string)pasteText.DataObject.GetData(DataFormats.UnicodeText)).Contains("base64"),"pasted Markdown keeps image data compact in the editor");
   editor.CaretIndex=beforeSave.Length;
   var url=disk.Split("](<")[1].Split(">)")[0];
   using(var stream=new MemoryStream(Convert.FromBase64String(url.Split(',')[1])))
   {
    var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
    Check(frame.PixelWidth==120&&frame.PixelHeight==60,"the saved Markdown alone contains a decodable PNG of the original dimensions");
   }
   Check(editor.Text==beforeSave,"save leaves the source editor compact");
   editor.Undo();Check(editor.Text==first,"saving preserves paste undo history");
   Wait((Task)Call(window,"SaveToPathAsync",source)!);Check(File.ReadAllText(source).Split("data:image/png;base64,").Length==2,"deleted screenshots are not saved in hidden metadata");
   editor.Redo();Check(editor.Text==beforeSave,"redo after saving restores image data");
   var target=Path.Combine(root,"另存 目录","new.md");Directory.CreateDirectory(Path.GetDirectoryName(target)!);
   Wait((Task)Call(window,"SaveToPathAsync",target)!);
   Check(File.ReadAllText(target)==disk&&Directory.GetFileSystemEntries(Path.GetDirectoryName(target)!).Length==1,"Save As is self-contained");
   var moved=Path.Combine(root,"移动后","only.md");Directory.CreateDirectory(Path.GetDirectoryName(moved)!);File.Copy(target,moved);
   Wait((Task)Call(window,"LoadFileAsync",moved)!);
   Check(!editor.Text.Contains("base64")&&editor.Text.Length<300,"reopening the single moved file restores compact editing");
   Wait((Task)Call(window,"SaveToPathAsync",moved)!);
   Check(File.ReadAllText(moved)==disk,"save after reopening preserves the original embedded data");
   target=moved;
   using(var resolver=new ResourceResolver()){var snapshotTask=preview.RenderAsync(editor.Text,Path.GetDirectoryName(target)!);Wait(snapshotTask);var snapshot=snapshotTask.Result;Check(snapshot.Images.Length==2&&snapshot.Warnings.Length==0&&snapshot.Images.All(i=>i.Data.StartsWith("data:image/png;base64,")),"real WebView preview resolves pasted images after Save As");
    var exports=Path.Combine(root,"exports");Directory.CreateDirectory(exports);var exporter=new ExportService();Wait(exporter.SaveHtmlAsync(Path.Combine(exports,"pasted.html"),snapshot,"截图测试"));Check(File.ReadAllText(Path.Combine(exports,"pasted.html")).Contains("data:image/png;base64,"),"HTML embeds the pasted screenshots");Wait(preview.SavePdfAsync(Path.Combine(exports,"pasted.pdf"),false));Check(new FileInfo(Path.Combine(exports,"pasted.pdf")).Length>1000,"PDF export completes with the screenshot document");var word=exporter.SaveWordAsync(Path.Combine(exports,"pasted.docx"),editor.Text,snapshot);Wait(word);using var archive=ZipFile.OpenRead(word.Result.Path);Check(word.Result.Warnings.Length==0&&archive.Entries.Any(e=>e.FullName.StartsWith("word/media/")),"Word export includes the pasted image as editable-document media");Wait(preview.CaptureAsync(Path.Combine(root,"preview.png")));}
   Call(window,"SetEditingMode",true,false);window.UpdateLayout();editor.CaretIndex=editor.Text.Length;Paste();
   Check(editor.Text.Split("![截图]").Length==4&&File.ReadAllText(moved)==disk,"pasting into a saved file creates no changes on disk until Save");
   Wait((Task)Call(window,"SaveToPathAsync",moved)!);
   Check(File.ReadAllText(moved).Split("data:image/png;base64,").Length==4&&Directory.GetFileSystemEntries(Path.GetDirectoryName(moved)!).Length==1,"subsequent pastes still use one file");
   var original=editor.Text;Failure(()=>Wait((Task)Call(window,"SaveToPathAsync",Path.Combine(root,"absent","missing.md"))!),"failed writes report an error");
   Check(editor.Text==original&&(string?)Field("filePath").GetValue(window)==moved,"save failure preserves document and destination");
   var oversized=typeof(MainWindow).Assembly.GetType("Inkstone.EmbeddedScreenshots",true)!;
   var session=Activator.CreateInstance(oversized)!;
   var key=(string)oversized.GetMethod("Add",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(session,[new string('a',1024*1024)])!;
   try { oversized.GetMethod("Serialize",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(session,[string.Concat(Enumerable.Repeat(key,33)),System.Text.Encoding.UTF8,"\n"]);throw new Exception("Oversized save succeeded"); }
   catch(TargetInvocationException ex) when(ex.InnerException is IOException){Check(true,"32 MB file limit is enforced before overwriting");}
   File.WriteAllText(Path.Combine(root,"report.json"),JsonSerializer.Serialize(new{status="passed",checks,version=typeof(MainWindow).Assembly.GetName().Version!.ToString(3),clipboardModified=false,published=false},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{Field("closingApproved").SetValue(window,true);window.Close();app.Shutdown();}
  return 0;
 }
}
