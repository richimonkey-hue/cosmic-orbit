using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;
using System.Diagnostics;
using System.Security.Cryptography;
class Setup {
 const string Title="Cosmic Orbit   /   Community Beta 2.1";
 static string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CosmicMonkeyDesigns","Cosmic Orbit Beta 2.1");
 static string exe=Path.Combine(home,"CosmicOrbit.exe");
 static string shortcut=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"Cosmic Orbit Beta 2.1.lnk");
 static void Alert(string s){MessageBox.Show(s,Title);}
 static bool Ask(string s){return MessageBox.Show(s,Title,MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;}
 static bool Same(Stream x,Stream y){using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(x))==Convert.ToBase64String(h.ComputeHash(y));}
 static void CheckPath(string p){
    for(var dir=new DirectoryInfo(p);dir!=null;dir=dir.Parent){
       if(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Install folders cannot be redirected links.");
    }
 }
 static void Link(bool remove){
    if(remove&&!File.Exists(shortcut))return;
    if(!remove&&File.Exists(shortcut))return;
    dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
    dynamic l=shell.CreateShortcut(shortcut);
    if(remove){if(String.Equals((string)l.TargetPath,exe,StringComparison.OrdinalIgnoreCase))File.Delete(shortcut);return;}
    l.TargetPath=exe;l.WorkingDirectory=home;l.IconLocation=exe+",0";l.Save();
 }
 [STAThread]static int Main(){
  try{
   Application.EnableVisualStyles();
   bool remove=File.Exists(exe);
   if(Process.GetProcessesByName("CosmicOrbit").Length>0){Alert("Finish any print or recording, then close Cosmic Orbit before running setup.");return 1;}
   bool desktop=false,launch=false;
   using(var f=new Form()){
     f.Text=Title; f.StartPosition=FormStartPosition.CenterScreen; f.FormBorderStyle=FormBorderStyle.FixedDialog;
     f.MaximizeBox=false; f.MinimizeBox=false; f.AutoScaleMode=AutoScaleMode.Dpi;
     f.AutoScaleDimensions=new System.Drawing.SizeF(96F,96F);
     f.ClientSize=new System.Drawing.Size(528,325);
     f.BackColor=System.Drawing.Color.FromArgb(16,24,50); f.ForeColor=System.Drawing.Color.White;
     f.Font=new System.Drawing.Font("Segoe UI",10); f.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
     f.Controls.Add(new Label{Left=24,Top=22,Width=470,Height=46,Text=remove?"Remove Cosmic Orbit?":"Cosmic Orbit",Font=new System.Drawing.Font("Segoe UI",21,System.Drawing.FontStyle.Bold)});
     f.Controls.Add(new Label{Left=27,Top=75,Width=478,Height=52,Text=remove?"Remove the app and shortcut. Your recordings, settings and changed files will stay in the installation folder.":"Community Edition 1.0.2 Beta 2.1   /   CosmicMonkeyDesigns\nInstalls for this Windows account only."});
     f.Controls.Add(new Label{Left=27,Top=128,Width=474,Height=54,ForeColor=System.Drawing.Color.LightSkyBlue,Text=home,AutoEllipsis=true});
     var link=new CheckBox{Left=28,Top=181,Width=465,Height=28,Text="Create a desktop shortcut",Checked=true,Visible=!remove};
     var run=new CheckBox{Left=28,Top=212,Width=465,Height=28,Text="Open Cosmic Orbit after setup",Checked=true,Visible=!remove};
     f.Controls.Add(link);f.Controls.Add(run);
     var ok=new Button{Left=325,Top=257,Width=170,Height=44,Text=remove?"Remove":"Install",BackColor=System.Drawing.Color.LightSkyBlue,ForeColor=System.Drawing.Color.MidnightBlue,FlatStyle=FlatStyle.Flat,DialogResult=DialogResult.OK};
     var exit=new Button{Left=203,Top=257,Width=110,Height=44,Text="Cancel",FlatStyle=FlatStyle.Flat,DialogResult=DialogResult.Cancel};
     f.Controls.Add(ok);f.Controls.Add(exit);f.CancelButton=exit;
     if(f.ShowDialog()!=DialogResult.OK)return 0;
     desktop=link.Checked;launch=run.Checked;
   }
   CheckPath(home);
   using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("app.zip"))
   using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
     if(remove){
       foreach(var e in zip.Entries){
        string file=Path.GetFullPath(Path.Combine(home,e.FullName));
        if(!file.StartsWith(home+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException();
        CheckPath(Path.GetDirectoryName(file));
        if(!File.Exists(file)||(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)continue;
        bool same;using(var a=e.Open())using(var b=File.OpenRead(file))same=Same(a,b);
        if(same)File.Delete(file);
       }
       try{Link(true);}catch{}
       Alert("Removal finished. Changed files, data and folders were left in place.\n"+home);return 0;
     }
     string stage=home+"-"+Guid.NewGuid().ToString("N");
     Directory.CreateDirectory(stage);
     try{
       foreach(var entry in zip.Entries){
         string dest=Path.GetFullPath(Path.Combine(stage,entry.FullName));
         if(!dest.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Unexpected file path.");
         if(String.IsNullOrEmpty(entry.Name))continue;
         Directory.CreateDirectory(Path.GetDirectoryName(dest));
         using(var input=entry.Open())using(var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write))input.CopyTo(output);
       }
       if(!File.Exists(Path.Combine(stage,"CosmicOrbit.exe")))throw new IOException("Incomplete application archive.");
       if(Directory.Exists(home)){
          foreach(var file in Directory.GetFiles(home,"*",SearchOption.TopDirectoryOnly))throw new IOException("Move remaining files out of the old beta folder first. Your files were left intact.");
          foreach(var dir in Directory.GetDirectories(home)){
             if(String.Equals(Path.GetFileName(dir),"Data",StringComparison.OrdinalIgnoreCase))continue;
             CheckEmpty(dir);
          }
          string backup=home+"-prior-"+Guid.NewGuid().ToString("N");
          Directory.Move(home,backup);
          try{Directory.Move(stage,home);}catch{Directory.Move(backup,home);throw;}
          Alert("Previous data was preserved in "+backup);
       }else Directory.Move(stage,home);
     }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
   }
   if(desktop)try{Link(false);}catch{Alert("Shortcut unavailable. Open "+exe);}
   if(launch)Process.Start(new ProcessStartInfo(exe){WorkingDirectory=home});else Alert("Installed in "+home);
   return 0;
  }catch(Exception ex){Alert(ex.Message);return 1;}
 }
 static void CheckEmpty(string dir){
   CheckPath(dir);
   if(Directory.GetFiles(dir).Length!=0)throw new IOException("A previous installation contains changed files. Move it aside before installing.");
   foreach(string sub in Directory.GetDirectories(dir))CheckEmpty(sub);
 }
}
