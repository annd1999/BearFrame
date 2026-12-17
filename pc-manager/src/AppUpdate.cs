using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

public sealed class UpdateManifest
{
    public string version { get; set; }
    public string url { get; set; }
    public string sha256 { get; set; }
    public string firmware_version { get; set; }
    public bool firmware_usb_required { get; set; }
}

public static class AppUpdate
{
    public static string FeedUrl =
        "https://raw.githubusercontent.com/annd1999/BearFrame/main/update.json";
    public static string CurrentVersion { get { return
        Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

    static Uri Https(string value)
    {
        Uri uri;
        if (!Uri.TryCreate(value,UriKind.Absolute,out uri) || uri.Scheme!=Uri.UriSchemeHttps)
            throw new InvalidDataException("更新地址必须使用 HTTPS。");
        return uri;
    }

    public static UpdateManifest Check()
    {
        string feed=FeedUrl;
        string config=Path.Combine(Path.GetDirectoryName(ApplicationPath()),"update-feed.txt");
        if(File.Exists(config)) feed=File.ReadAllText(config).Trim();
        if (String.IsNullOrWhiteSpace(feed))
            throw new InvalidOperationException("尚未配置更新发布地址。");
        using(var client=new WebClient()) {
            client.Encoding=Encoding.UTF8;
            string json=client.DownloadString(Https(feed));
            var manifest=new JavaScriptSerializer().Deserialize<UpdateManifest>(json);
            Version parsed;
            if(manifest==null || !Version.TryParse(manifest.version,out parsed) ||
                String.IsNullOrWhiteSpace(manifest.url) ||
                String.IsNullOrWhiteSpace(manifest.sha256) || manifest.sha256.Length!=64)
                throw new InvalidDataException("更新清单缺少版本、下载地址或 SHA-256。");
            Https(manifest.url);
            return manifest;
        }
    }

    public static bool IsNewer(UpdateManifest manifest)
    {
        return new Version(manifest.version)>new Version(CurrentVersion);
    }

    public static string Download(UpdateManifest manifest)
    {
        string folder=Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"BearFrame","Updates");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"BearFrame-"+manifest.version+".exe");
        string partial=path+".download";
        try {
            using(var client=new WebClient()) client.DownloadFile(Https(manifest.url),partial);
            using(var stream=File.OpenRead(partial))
            using(var sha=SHA256.Create()) {
                string actual=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
                if(!String.Equals(actual,manifest.sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("下载文件的 SHA-256 校验失败。");
            }
            if(File.Exists(path)) File.Delete(path);
            File.Move(partial,path);
            return path;
        } finally { if(File.Exists(partial)) File.Delete(partial); }
    }

    public static void Install(string downloaded)
    {
        string target=ApplicationPath();
        Process.Start(new ProcessStartInfo(downloaded,
            "--apply-update \""+target+"\" "+Process.GetCurrentProcess().Id) {
            UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(downloaded) });
    }

    static string ApplicationPath() { return Assembly.GetExecutingAssembly().Location; }

    public static void Apply(string target,string processId)
    {
        int pid;
        if(!Int32.TryParse(processId,out pid)) return;
        try { Process.GetProcessById(pid).WaitForExit(30000); }
        catch(ArgumentException) { }
        string source=ApplicationPath();
        string backup=target+".old";
        for(int attempt=0;attempt<30;attempt++) {
            try {
                if(File.Exists(backup)) File.Delete(backup);
                File.Move(target,backup);
                try { File.Copy(source,target); }
                catch { File.Move(backup,target); throw; }
                Process.Start(new ProcessStartInfo(target) { UseShellExecute=true });
                return;
            } catch(IOException) { Thread.Sleep(1000); }
        }
        throw new IOException("无法替换正在运行的程序，请关闭旧版本后重试。");
    }
}
