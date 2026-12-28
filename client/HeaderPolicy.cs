using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

// An ordinary child of an explicitly installed, tested Oopz build only.
// File checks use on-disk release data. There is no process memory access.
internal static class HeaderPolicy {
 [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr OpenProcess(uint rights,bool inherit,int pid);
 [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
 static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder path,ref int length);
 [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr h);
 internal static bool Matches(Process p,string root){
  if(p==null||string.IsNullOrEmpty(root))return false;
  var h=IntPtr.Zero;
  try{
   if(p.HasExited)return false;
   using(var self=Process.GetCurrentProcess())if(p.SessionId!=self.SessionId)return false;
   h=OpenProcess(0x1000,false,p.Id); // PROCESS_QUERY_LIMITED_INFORMATION
   if(h==IntPtr.Zero)return false;
   var b=new StringBuilder(32768);int n=b.Capacity;
   if(!QueryFullProcessImageName(h,0,b,ref n)||p.HasExited)return false;
   return string.Equals(b.ToString(),Path.GetFullPath(Path.Combine(root,VoiceLifetime.AppName+".exe")),StringComparison.OrdinalIgnoreCase);
  }catch{return false;}
  finally{if(h!=IntPtr.Zero)CloseHandle(h);}
 }
 static bool MatchFile(string path,long size,string hash){
  var f=new FileInfo(path);
  if(!f.Exists||f.Length!=size||(f.Attributes&FileAttributes.ReparsePoint)!=0)return false;
  using(var fh=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
  using(var sha=SHA256.Create())
   return string.Equals(BitConverter.ToString(sha.ComputeHash(fh)).Replace("-",""),hash,StringComparison.Ordinal);
 }
 internal static bool Supports(string root){
  try{
   if(string.IsNullOrEmpty(root)||!Path.IsPathRooted(root)||root.StartsWith(@"\\",StringComparison.Ordinal))return false;
   var data=Path.Combine(root,"data");
   if(((File.GetAttributes(root)|File.GetAttributes(data))&FileAttributes.ReparsePoint)!=0)return false;
   return MatchFile(Path.Combine(root,"oopz.exe"),485256,"9A9672076980AF880C94F66167FF49221E9145D2F629D230B95ACFCFA7E604FD")
    &&MatchFile(Path.Combine(data,"app.so"),34341768,"071A2C31D3A963D5E67E781887C53CF6453818487BA7ADAF9272249E7574C2DA")
    &&MatchFile(Path.Combine(root,"flutter_windows.dll"),21301648,"488A52DCE12DD20EFDFB0DE03D2FEDC72953EBC7A8B148B446CF0ECF834CB46B");
  }catch{return false;}
 }
 internal static bool CanShow(Process p){
#if VERIFY
  return false;
#else
  var folder=Entry.Root();
  return Entry.InstalledCopy&&Matches(p,folder)&&Entry.ManagedCopy()&&Supports(folder)&&Matches(p,folder);
#endif
 }
}
