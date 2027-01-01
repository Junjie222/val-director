using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
namespace ValorantMvm;

sealed record DisplayCard(string Name,uint Vendor,long DedicatedBytes);

// Startup checks for a PC the app has never seen: an incomplete unzip, a folder the app cannot work from, and a laptop that starts it on
// the slower of two graphics cards. The decisions are plain functions (PcChecksVerification); only the outer methods look at the PC.
static class PcChecks
{
 internal const string ReleaseList="release-files.json",ReleaseSchema="valorant-director-release-1";
 // ---------- files ----------
 // A release lists its files. Only presence and size are looked at, so this costs a few milliseconds; a build without a list is not checked.
 internal static StartupIssue? FilesIssue(string appRoot)
 {
  var list=Path.Combine(appRoot,ReleaseList);if(!File.Exists(list))return null;var bad=new List<string>();var extra=new List<string>();var listed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var count=0;
  try
  {
   using var json=ReplayPreparationPaths.ReadJson(list,4*1024*1024);if(json.RootElement.GetProperty("schema").GetString()!=ReleaseSchema)return null;
   foreach(var row in json.RootElement.GetProperty("files").EnumerateArray())
   {
    count++;var name=row.GetProperty("path").GetString()??"";listed.Add(name.Replace('\\','/'));var file=new FileInfo(Path.Combine(appRoot,name));
    if(!file.Exists||file.Length!=row.GetProperty("bytes").GetInt64())bad.Add(name);
   }
   if(bad.Count==0)
   {
    foreach(var toolFolder in new[]{"map-tools","replay-tools"})
    {
     var full=Path.Combine(appRoot,toolFolder);if(!Directory.Exists(full))continue;
     foreach(var file in Directory.EnumerateFiles(full,"*",SearchOption.AllDirectories))
     {
      var rel=Path.GetRelativePath(appRoot,file).Replace('\\','/');
      var leaf=Path.GetFileName(file);
      if(leaf.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase)||leaf.Equals("Thumbs.db",StringComparison.OrdinalIgnoreCase)||leaf.Equals(".DS_Store",StringComparison.OrdinalIgnoreCase))continue;
      if(!listed.Contains(rel))extra.Add(rel);
     }
    }
   }
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException){bad.Add(ReleaseList);}
  if(bad.Count>0)
  {
   var what=bad.Count==1?$"{bad[0]} is missing or changed.":$"{bad.Count} of {count} files are missing or changed, for example {bad[0]}.";
   return new("files",false,"This copy is not complete",what+" Unzip the whole download again into a new folder. If a file goes missing again, look in your antivirus program's quarantine.");
  }
  if(extra.Count>0)
  {
   var what=extra.Count==1?$"{extra[0]} is left over from another version.":$"{extra.Count} leftover files were found in the tools folders (for example {extra[0]}), which usually happens when a new version is unzipped over an old one.";
   return new("files",false,"Old version files were left in this folder",what+" Delete the Valorant Director app folder and unzip the download into a fresh folder. Your projects and prepared matches are stored separately and stay safe.");
  }
  return null;
 }
 // ---------- app folder ----------
 internal static StartupIssue? FolderIssue(string appRoot)
 {
  var network=appRoot.StartsWith(@"\\",StringComparison.Ordinal);
  if(!network)try{network=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(appRoot))!).DriveType==DriveType.Network;}catch(Exception error)when(error is ArgumentException or IOException){}
  return FolderIssue(appRoot,network,new[]{"OneDrive","OneDriveConsumer","OneDriveCommercial"}.Select(Environment.GetEnvironmentVariable));
 }
 internal static StartupIssue? FolderIssue(string appRoot,bool network,IEnumerable<string?> oneDrive)
 {
  if(network)return new("folder",false,"The app is in a network folder","Replays and maps cannot be prepared from there. Move the app folder to a drive in this PC and start it again.");
  return oneDrive.Any(root=>!string.IsNullOrWhiteSpace(root)&&Path.IsPathFullyQualified(root)&&PreparationStorage.Contains(root,appRoot))?
   new("folder",false,"The app is in a OneDrive folder","OneDrive can take program files off this PC to save space, and then the app stops working. Move the app folder out of OneDrive, for example to C:\\Valorant Director."):null;
 }
 // ---------- drives ----------
 // FAT32 ends every file at 4 GB, which a long movie reaches. Other formats have no such limit.
 internal static StartupIssue? DriveIssue(string outputFolder)
 {
  try{var root=Path.GetPathRoot(Path.GetFullPath(outputFolder));return root is null||root.StartsWith(@"\\",StringComparison.Ordinal)?null:DriveIssue(outputFolder,new DriveInfo(root).DriveFormat);}
  catch(Exception error)when(error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException){return null;}
 }
 internal static StartupIssue? DriveIssue(string outputFolder,string format)=>format is "FAT32" or "FAT"?
  new("drive",false,"Renders are limited to 4 GB",$"Renders go to {outputFolder}. That drive uses {format}, which cannot hold a larger file, so a long movie would stop there. Choose a folder on another drive in Render."):null;
 // ---------- graphics cards ----------
 // A laptop with two cards starts a program it does not know on the slower one. Speaks up only when a card with clearly more memory of its own is there.
 internal static StartupIssue? SlowCardIssue(string? renderer,IReadOnlyList<DisplayCard> cards)=>FasterCard(renderer,cards) is not { } faster?null:
  new("card",false,"Director runs on the slower graphics card",$"It is using {renderer}, and this PC also has {faster.Name}. Choose the faster card, then start Director again. If this message comes back, set Valorant-Director.exe to High performance in Windows Settings > System > Display > Graphics.");
 internal static DisplayCard? FasterCard(string? renderer,IReadOnlyList<DisplayCard> cards)
 {
  if(string.IsNullOrWhiteSpace(renderer))return null;
  // The driver adds to the name ("NVIDIA GeForce RTX 4060/PCIe/SSE2"), so the longest name inside it is the card in use.
  var used=cards.Where(c=>c.Name.Length>0&&renderer.Contains(c.Name,StringComparison.OrdinalIgnoreCase)).OrderByDescending(c=>c.Name.Length).FirstOrDefault();if(used is null)return null;
  return cards.Where(c=>c.Name!=used.Name&&c.Vendor is 0x10DE or 0x1002 or 0x8086&&c.DedicatedBytes>=2L<<30&&c.DedicatedBytes>=2*Math.Max(used.DedicatedBytes,1L<<29)).MaxBy(c=>c.DedicatedBytes);
 }
 internal static StartupIssue? SlowCardIssue(string? renderer)
 {
  try{return SlowCardIssue(renderer,Cards());}
  catch(Exception error)when(error is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException){return null;}
 }
 // The choice Windows Settings writes for one program. Only the button on Home calls this.
 internal static void PreferFastCard(string exe)
 {
  using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");key.SetValue(exe,"GpuPreference=2;",RegistryValueKind.String);
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct AdapterDesc{[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Description;public uint Vendor,Device,SubSys,Revision;public nuint DedicatedVideo,DedicatedSystem,SharedSystem;public long Luid;public uint Flags;}
 [ComImport,Guid("29038f61-3839-4626-91fd-086879011a05"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IAdapter1
 {void SetPrivateData();void SetPrivateDataInterface();void GetPrivateData();void GetParent();void EnumOutputs();void GetDesc();void CheckInterfaceSupport();[PreserveSig]int GetDesc1(out AdapterDesc desc);}
 [ComImport,Guid("770aae78-f26f-4dba-a829-253c83d1b387"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IFactory1
 {void SetPrivateData();void SetPrivateDataInterface();void GetPrivateData();void GetParent();void EnumAdapters();void MakeWindowAssociation();void GetWindowAssociation();void CreateSwapChain();void CreateSoftwareAdapter();[PreserveSig]int EnumAdapters1(uint index,out IAdapter1? adapter);}
 [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid id,[MarshalAs(UnmanagedType.Interface)]out IFactory1? factory);
 internal static IReadOnlyList<DisplayCard> Cards()
 {
  var cards=new List<DisplayCard>();if(CreateDXGIFactory1(typeof(IFactory1).GUID,out var factory)<0||factory is null)return cards;
  try
  {
   for(uint i=0;i<16&&factory.EnumAdapters1(i,out var adapter)>=0&&adapter is not null;i++)
    try{if(adapter.GetDesc1(out var d)>=0&&(d.Flags&2)==0)cards.Add(new(d.Description.Trim(),d.Vendor,(long)d.DedicatedVideo));}finally{Marshal.ReleaseComObject(adapter);}// 2 = Windows' own software card
  }
  finally{Marshal.ReleaseComObject(factory);}
  return cards;
 }
}
