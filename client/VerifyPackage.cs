// Compare the just-compiled package with local sources without running the client.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

static class VerifyPackage {
 static void Require(bool ok, string why) {
  if(!ok) throw new InvalidDataException(why);
 }
 static void Main(string[] args) {
  Require(args.Length==3, "Expected a local build, version and flavor");
  bool release=args[2]=="release";
  Require(release||args[2]=="verify","Unknown build flavor");
  var pack=File.ReadAllBytes(args[0]);
  var app=Assembly.Load(pack);
  var version=args[1]+".0";
  Require(app.GetName().Version.ToString()==version,"Assembly version");
  Require(FileVersionInfo.GetVersionInfo(args[0]).FileVersion==version,"File version");
  var expected=new Dictionary<string,string> {
   {"group",release?@"..\private\team.bin":@".build\team.bin"},
   {"TongPing.Media.exe","CardRtc.exe"},
   {"Microsoft.Web.WebView2.Core.dll",@"webview\lib\net462\Microsoft.Web.WebView2.Core.dll"},
   {"Microsoft.Web.WebView2.WinForms.dll",@"webview\lib\net462\Microsoft.Web.WebView2.WinForms.dll"},
   {"WebView2Loader.dll",@"webview\runtimes\win-x64\native\WebView2Loader.dll"},
   {"WebView2-LICENSE.txt",@"webview\LICENSE.txt"},
   {"WebView2-NOTICE.txt",@"webview\NOTICE.txt"},
   {"SDK-LICENSE.txt",@"..\licenses\LiveKit-Client-LICENSE.txt"},
   {"Media-licenses.txt","Media-licenses.txt"},
   {"OopzButton.html","OopzButton.html"},
   {"neon.ico","neon.ico"},
   {"neon-live.ico","neon-live.ico"}
  };
  foreach(string name in ("index.html ui.css ui.js audience.js native-video.js network.js team.js adaptive.js "+
    "meter.js health.js diagnosis.js sync.js version.js livekit-client.umd.min.js terminal.webp signal.png signal.gif "+
    "setup.html setup.css setup.js").Split(' ')) expected.Add(name,Path.Combine("app",name));
  Require(expected.Count==app.GetManifestResourceNames().Length,"Unexpected resources");
  foreach(var file in expected) {
   using(var source=app.GetManifestResourceStream(file.Key))
   using(var data=new MemoryStream()) {
    Require(source!=null,"Missing "+file.Key);
    source.CopyTo(data);
    Require(data.ToArray().SequenceEqual(File.ReadAllBytes(file.Value)),"Resource mismatch: "+file.Key);
   }
  }
  Require(new FileInfo(expected["group"]).Length==32,"Group key length");
  Require((app.GetType("InstallTests")==null)==release,"Wrong build flavor");
  if(release) {
   var text=Encoding.UTF8.GetString(pack);
   var even=Encoding.Unicode.GetString(pack);
   var odd=Encoding.Unicode.GetString(pack,1,pack.Length-1);
   foreach(string label in new[]{"TP_LAB_","install-lab","TestBlocked.exe","TP_TEST_TLS"})
    Require(!text.Contains(label)&&!even.Contains(label)&&!odd.Contains(label),"Lab-only flag in release");
  }
  Console.WriteLine("PASS "+args[2]+" v"+args[1]+", "+expected.Count+" verified resources");
 }
}
