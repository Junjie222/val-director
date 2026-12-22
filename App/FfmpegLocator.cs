using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
namespace ValorantMvm;

// Lets someone point the app at the ffmpeg they already have. MP4 (H.264) works without one; H.265, ProRes and videos on in-world screens need it.
static class FfmpegLocator
{
 // Asks for ffmpeg.exe, tries it and keeps it. Null when the window was closed, else what to show; Found tells whether it is now in use.
 internal static async Task<(bool Found,string Text)?> AskAsync(Window owner)
 {
  var dialog=new OpenFileDialog{Title="Locate ffmpeg",Filter="ffmpeg (ffmpeg.exe)|ffmpeg.exe",CheckFileExists=true,Multiselect=false};if(dialog.ShowDialog(owner)!=true)return null;
  try{if(await ProblemAsync(dialog.FileName) is { } problem)return(false,problem);new PhotographicSettings().SaveFfmpeg(dialog.FileName);return(true,"ffmpeg is ready.");}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException){return(false,"The ffmpeg location could not be saved: "+error.Message);}
 }
 // Null when this ffmpeg can write every movie format the app offers. Small builds leave out encoders or the colour converter.
 internal static async Task<string?> ProblemAsync(string executable)
 {
  try
  {
   var encoders=await OutputAsync(executable,"-encoders");var filters=await OutputAsync(executable,"-filters");
   var missing=new[]{("libx264",encoders),("libx265",encoders),("prores_ks",encoders),("aac",encoders),("zscale",filters)}.Where(x=>!x.Item2.Split('\n').Any(l=>l.Split(' ',StringSplitOptions.RemoveEmptyEntries) is {Length:>1} w&&w[1]==x.Item1)).Select(x=>x.Item1).ToArray();
   return missing.Length==0?null:$"This ffmpeg cannot write every format (it has no {string.Join(", ",missing)}). Use a full build.";
  }
  catch(Exception error)when(error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException){return "This file did not answer like ffmpeg.";}
 }
 static async Task<string> OutputAsync(string executable,string what)
 {
  using var process=Process.Start(new ProcessStartInfo(executable){ArgumentList={"-hide_banner",what},UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true})??throw new IOException("ffmpeg did not start.");
  using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(20));
  try{var error=process.StandardError.ReadToEndAsync(limit.Token);var text=await process.StandardOutput.ReadToEndAsync(limit.Token);await error;await process.WaitForExitAsync(limit.Token);return text;}
  finally{if(!process.HasExited)try{process.Kill(true);}catch(InvalidOperationException){}}
 }
}
