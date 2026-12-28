using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

// Reads only the local account's public display name. Do not infer the current
// player from the most recent historical account or from another user's row.
public static class PlayerName {
 const string Key="user_detail_cache_key";
 const int MaxBytes=65536;

 public static string Read(){
  try{
   int session;
   using(var me=Process.GetCurrentProcess())session=me.SessionId;
   var clients=Process.GetProcessesByName("oopz");
   try{
    Process current=null;
    foreach(var p in clients){
     if(p.SessionId!=session||p.HasExited)continue;
     if(current!=null)return "";
     current=p;
    }
    if(current==null)return "";
    var started=current.StartTime.ToUniversalTime();
    var basePath=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    if(String.IsNullOrEmpty(basePath))return "";
    var name=FromCache(Path.Combine(basePath,"oopz"),started);
    return current.HasExited?"":name;
   }finally{foreach(var p in clients)p.Dispose();}
  }catch{return "";}
 }

 static bool Redirected(FileSystemInfo f){
  return (f.Attributes & FileAttributes.ReparsePoint)!=0;
 }
 static bool AccountFolder(string name){
  if(name.Length!=32)return false;
  foreach(char c in name)if(!Uri.IsHexDigit(c))return false;
  return true;
 }
 static string FromCache(string path,DateTime startedUtc){
  var root=new DirectoryInfo(path);
  if(!root.Exists||Redirected(root))return "";
  FileInfo file=null;string account=null;
  foreach(var dir in root.EnumerateDirectories()){
   if(!AccountFolder(dir.Name)||Redirected(dir))continue;
   var folder=new DirectoryInfo(Path.Combine(dir.FullName,Key));
   if(!folder.Exists||Redirected(folder))continue;
   var f=new FileInfo(Path.Combine(folder.FullName,Key));
   if(!f.Exists||Redirected(f)||f.LastWriteTimeUtc<startedUtc)continue;
   // Switching accounts in one app session is ambiguous. Never choose by age.
   if(file!=null||f.LastWriteTimeUtc>DateTime.UtcNow)return "";
   file=f;account=dir.Name;
  }
  if(file==null||file.Length<2||file.Length>MaxBytes)return "";
  DateTime stamp=file.LastWriteTimeUtc;
  byte[] content=new byte[(int)file.Length];
  using(var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
   if(stream.Length!=content.Length)return "";
   int n=0;
   while(n<content.Length){
    int read=stream.Read(content,n,content.Length-n);
    if(read==0)return "";
    n+=read;
   }
   if(stream.Length!=content.Length)return "";
  }
  file.Refresh();
  if(!file.Exists||Redirected(file)||file.LastWriteTimeUtc!=stamp||file.Length!=content.Length)return "";
  var json=new JavaScriptSerializer{MaxJsonLength=MaxBytes,RecursionLimit=32};
  var envelope=json.DeserializeObject(new UTF8Encoding(false,true).GetString(content).TrimStart('\uFEFF')) as IDictionary<string,object>;
  object value;
  if(envelope==null||!envelope.TryGetValue(Key,out value)||!(value is string))return "";
  var data=json.DeserializeObject((string)value) as IDictionary<string,object>;
  if(data==null||!data.TryGetValue("data",out value))return "";
  var profile=value as IDictionary<string,object>;
  if(profile==null||!profile.TryGetValue("uid",out value)||!String.Equals(value as string,account,StringComparison.Ordinal))return "";
  if(!profile.TryGetValue("name",out value))return "";
  string name=value as string;
  if(String.IsNullOrWhiteSpace(name)||name.Length>64)return "";
  foreach(char c in name){
   if(Char.IsControl(c)||(c>='\u2028'&&c<='\u202E')||(c>='\u2066'&&c<='\u2069'))return "";
  }
  return name;
 }
}
